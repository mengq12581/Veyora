using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>节点在 Studio 流程画布上的布局数据（仅数据边界，不含任何 UI 类型）。</summary>
    public sealed class NodeLayoutEntry
    {
        internal NodeLayoutEntry(double x, double y, bool collapsed)
        {
            X = x;
            Y = y;
            Collapsed = collapsed;
        }

        /// <summary>画布 X 坐标。</summary>
        public double X { get; }

        /// <summary>画布 Y 坐标。</summary>
        public double Y { get; }

        /// <summary>节点是否折叠。</summary>
        public bool Collapsed { get; }
    }

    /// <summary>流程画布视口数据边界（平移与缩放）。</summary>
    public sealed class ViewportLayoutEntry
    {
        internal ViewportLayoutEntry(double offsetX, double offsetY, double zoom)
        {
            OffsetX = offsetX;
            OffsetY = offsetY;
            Zoom = zoom;
        }

        /// <summary>视口水平平移量。</summary>
        public double OffsetX { get; }

        /// <summary>视口垂直平移量。</summary>
        public double OffsetY { get; }

        /// <summary>缩放倍率（必须大于 0）。</summary>
        public double Zoom { get; }
    }

    /// <summary>
    /// Studio 布局/视口数据边界：保存在顶层 <c>extensions["studio.layout"]</c>，节点键严格使用节点 ID，
    /// 不污染 node.Parameters；未知扩展键与结构内未知字段在读写/操作中保持原样。
    /// </summary>
    public static class StudioLayoutService
    {
        /// <summary>布局与视口扩展键。</summary>
        public const string ExtensionKey = "studio.layout";

        /// <summary>当前布局扩展内部版本。</summary>
        public const int LayoutVersion = 1;

        /// <summary>读取节点布局；未配置时返回 false。</summary>
        public static bool TryGetNodeLayout<TStation>(
            ProjectDocument<TStation> document,
            string flowName,
            string nodeId,
            out NodeLayoutEntry entry)
        {
            entry = null;
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (string.IsNullOrWhiteSpace(flowName) || string.IsNullOrWhiteSpace(nodeId))
            {
                return false;
            }

            JObject root;
            if (!TryGetLayoutRoot(document.Extensions, out root))
            {
                return false;
            }

            JObject flowObject = TryGetChildObject(root, "flows", flowName);
            if (flowObject == null)
            {
                return false;
            }

            JObject nodesObject = TryGetChildObject(flowObject, "nodes", nodeId);
            if (nodesObject == null)
            {
                return false;
            }

            double x = ReadFiniteNumber(nodesObject, "x", 0.0);
            double y = ReadFiniteNumber(nodesObject, "y", 0.0);
            bool collapsed = ReadBoolean(nodesObject, "collapsed", false);
            entry = new NodeLayoutEntry(x, y, collapsed);
            return true;
        }

        /// <summary>设置节点布局（按节点 ID），保留布局内未知字段与其他扩展。</summary>
        public static void SetNodeLayout<TStation>(
            ProjectDocument<TStation> document,
            ProjectFlow<TStation> flow,
            string nodeId,
            double x,
            double y,
            bool collapsed = false)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            RequireFinite(x, "x");
            RequireFinite(y, "y");
            if (FindNode(flow, nodeId) == null)
            {
                throw new ArgumentException("流程中不存在节点 ID：" + (nodeId ?? "(空)"), nameof(nodeId));
            }

            JObject root = GetOrCreateLayoutRoot(document);
            JObject flowObject = GetOrCreateChildObject(root, "flows", flow.Name ?? string.Empty);
            JObject nodesObject = GetOrCreateChildObject(flowObject, "nodes");
            JObject nodeObject = GetOrCreateChildObject(nodesObject, nodeId);
            nodeObject["x"] = x;
            nodeObject["y"] = y;
            nodeObject["collapsed"] = collapsed;
        }

        /// <summary>读取流程视口；未配置时返回 false。</summary>
        public static bool TryGetViewport<TStation>(
            ProjectDocument<TStation> document,
            string flowName,
            out ViewportLayoutEntry viewport)
        {
            viewport = null;
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            JObject root;
            if (string.IsNullOrWhiteSpace(flowName) || !TryGetLayoutRoot(document.Extensions, out root))
            {
                return false;
            }

            JObject flowObject = TryGetChildObject(root, "flows", flowName);
            if (flowObject == null)
            {
                return false;
            }

            JObject viewportObject = TryGetChildObject(flowObject, "viewport", null);
            if (viewportObject == null)
            {
                return false;
            }

            double offsetX = ReadFiniteNumber(viewportObject, "offsetX", 0.0);
            double offsetY = ReadFiniteNumber(viewportObject, "offsetY", 0.0);
            double zoom = ReadFiniteNumber(viewportObject, "zoom", 1.0);
            if (zoom <= 0.0)
            {
                throw new InvalidDataException("studio.layout 视口 zoom 必须大于 0：" + zoom);
            }

            viewport = new ViewportLayoutEntry(offsetX, offsetY, zoom);
            return true;
        }

        /// <summary>设置流程视口（保留未知字段）。</summary>
        public static void SetViewport<TStation>(
            ProjectDocument<TStation> document,
            ProjectFlow<TStation> flow,
            double offsetX,
            double offsetY,
            double zoom)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            RequireFinite(offsetX, "offsetX");
            RequireFinite(offsetY, "offsetY");
            RequireFinite(zoom, "zoom");
            if (zoom <= 0.0)
            {
                throw new ArgumentOutOfRangeException(nameof(zoom), "视口缩放必须大于 0。");
            }

            JObject root = GetOrCreateLayoutRoot(document);
            JObject flowObject = GetOrCreateChildObject(root, "flows", flow.Name ?? string.Empty);
            JObject viewportObject = GetOrCreateChildObject(flowObject, "viewport");
            viewportObject["offsetX"] = offsetX;
            viewportObject["offsetY"] = offsetY;
            viewportObject["zoom"] = zoom;
        }

        /// <summary>移除指定流程内若干节点的布局条目，返回实际移除数量；视口与其他节点保持不变。</summary>
        public static int RemoveNodeLayouts<TStation>(
            ProjectDocument<TStation> document,
            string flowName,
            IEnumerable<string> nodeIds)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (nodeIds == null || string.IsNullOrWhiteSpace(flowName))
            {
                return 0;
            }

            JObject root;
            if (!TryGetLayoutRoot(document.Extensions, out root))
            {
                return 0;
            }

            JObject flowObject = TryGetChildObject(root, "flows", flowName);
            if (flowObject == null)
            {
                return 0;
            }

            JObject nodesObject = TryGetChildObject(flowObject, "nodes", null);
            if (nodesObject == null)
            {
                return 0;
            }

            int removed = 0;
            foreach (string nodeId in nodeIds)
            {
                if (!string.IsNullOrEmpty(nodeId) && nodesObject.Remove(nodeId))
                {
                    removed++;
                }
            }

            return removed;
        }

        /// <summary>
        /// 流程重命名时同步迁移 <c>extensions["studio.layout"].flows</c> 下的流程键（保留所有节点坐标、视口与未知字段）。
        /// 新流程键已存在且与旧名称不同时抛出 <see cref="InvalidOperationException"/>（错误信息含 STUDIO_LAYOUT_FLOW_KEY_CONFLICT）；
        /// 旧流程键不存在（或新旧同名）时返回 false 且不改动布局。
        /// </summary>
        public static bool RenameFlowLayout<TStation>(
            ProjectDocument<TStation> document,
            string oldFlowName,
            string newFlowName)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (string.IsNullOrWhiteSpace(oldFlowName))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(newFlowName))
            {
                throw new ArgumentException("新流程名称不能为空。", nameof(newFlowName));
            }

            JObject root;
            if (!TryGetLayoutRoot(document.Extensions, out root))
            {
                return false;
            }

            JObject flowsObject = TryGetChildObject(root, "flows", null);
            if (flowsObject == null)
            {
                return false;
            }

            JProperty oldProperty = flowsObject.Property(oldFlowName);
            if (oldProperty == null)
            {
                return false;
            }

            if (string.Equals(oldFlowName, newFlowName, StringComparison.Ordinal))
            {
                return false;
            }

            if (flowsObject.Property(newFlowName) != null)
            {
                throw new InvalidOperationException("STUDIO_LAYOUT_FLOW_KEY_CONFLICT");
            }

            // 原地替换属性名，保留该流程在 flows 中的相对顺序与全部节点坐标、视口及未知字段。
            oldProperty.Replace(new JProperty(newFlowName, oldProperty.Value));
            return true;
        }

        /// <summary>
        /// 流程删除时移除 <c>extensions["studio.layout"].flows</c> 下的对应流程键（不动其他流程与顶层未知扩展）；
        /// 返回 true 表示实际移除了布局键，未找到时返回 false 且不改动布局。
        /// </summary>
        public static bool RemoveFlowLayout<TStation>(
            ProjectDocument<TStation> document,
            string flowName)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (string.IsNullOrWhiteSpace(flowName))
            {
                return false;
            }

            JObject root;
            if (!TryGetLayoutRoot(document.Extensions, out root))
            {
                return false;
            }

            JObject flowsObject = TryGetChildObject(root, "flows", null);
            if (flowsObject == null)
            {
                return false;
            }

            JProperty property = flowsObject.Property(flowName);
            if (property == null)
            {
                return false;
            }

            property.Remove();
            return true;
        }

        internal sealed class LegacyLayoutKeyChange
        {
            internal LegacyLayoutKeyChange(string flowName, string oldKey, string newKey)
            {
                FlowName = flowName;
                OldKey = oldKey;
                NewKey = newKey;
            }

            internal string FlowName { get; }

            internal string OldKey { get; }

            internal string NewKey { get; }
        }

        internal static List<LegacyLayoutKeyChange> PlanLegacyLayoutKeyMigration(
            Dictionary<string, JToken> extensions,
            Dictionary<string, Dictionary<string, string>> flowNameMaps,
            List<string> errors)
        {
            var changes = new List<LegacyLayoutKeyChange>();
            if (extensions == null || flowNameMaps == null || flowNameMaps.Count == 0)
            {
                return changes;
            }

            JToken token;
            if (!extensions.TryGetValue(ExtensionKey, out token) || token == null)
            {
                return changes;
            }

            JObject root = token as JObject;
            if (root == null)
            {
                if (errors != null)
                {
                    errors.Add("STUDIO_LAYOUT_INVALID: studio.layout 扩展必须为 JSON 对象");
                }

                return changes;
            }

            JToken flowsToken;
            if (!root.TryGetValue("flows", out flowsToken) || flowsToken == null || flowsToken.Type == JTokenType.Null)
            {
                return changes;
            }

            JObject flowsObject = flowsToken as JObject;
            if (flowsObject == null)
            {
                if (errors != null)
                {
                    errors.Add("STUDIO_LAYOUT_INVALID: studio.layout.flows 必须为 JSON 对象");
                }

                return changes;
            }

            foreach (JProperty flowProperty in flowsObject.Properties())
            {
                Dictionary<string, string> nameMap;
                if (!flowNameMaps.TryGetValue(flowProperty.Name, out nameMap))
                {
                    continue;
                }

                JObject flowObject = flowProperty.Value as JObject;
                if (flowObject == null)
                {
                    continue;
                }

                JToken nodesToken;
                if (!flowObject.TryGetValue("nodes", out nodesToken))
                {
                    continue;
                }

                JObject nodesObject = nodesToken as JObject;
                if (nodesObject == null)
                {
                    if (errors != null)
                    {
                        errors.Add("STUDIO_LAYOUT_INVALID: studio.layout.flows." + flowProperty.Name + ".nodes 必须为 JSON 对象");
                    }

                    continue;
                }

                foreach (JProperty nodeProperty in nodesObject.Properties())
                {
                    string newId;
                    if (!nameMap.TryGetValue(nodeProperty.Name, out newId)
                        || string.Equals(nodeProperty.Name, newId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string existingOwnerNewId;
                    bool targetKeyIsMovingAway = nameMap.TryGetValue(newId, out existingOwnerNewId)
                        && !string.Equals(existingOwnerNewId, newId, StringComparison.Ordinal);
                    if (nodesObject.Property(newId) != null && !targetKeyIsMovingAway)
                    {
                        if (errors != null)
                        {
                            errors.Add("STUDIO_LAYOUT_KEY_CONFLICT: 布局键 " + nodeProperty.Name + " 迁移到 " + newId + " 时目标键已存在");
                        }

                        continue;
                    }

                    changes.Add(new LegacyLayoutKeyChange(flowProperty.Name, nodeProperty.Name, newId));
                }
            }

            return changes;
        }

        internal static void ApplyLegacyLayoutKeyMigration(
            Dictionary<string, JToken> extensions,
            List<LegacyLayoutKeyChange> changes)
        {
            if (changes == null || changes.Count == 0)
            {
                return;
            }

            var pending = new List<KeyValuePair<string, KeyValuePair<string, JToken>>>();
            foreach (LegacyLayoutKeyChange change in changes)
            {
                JObject nodesObject;
                if (!TryGetLayoutNodesObject(extensions, change.FlowName, out nodesObject))
                {
                    continue;
                }

                JProperty property = nodesObject.Property(change.OldKey);
                if (property == null)
                {
                    continue;
                }

                JToken value = property.Value;
                property.Remove();
                pending.Add(new KeyValuePair<string, KeyValuePair<string, JToken>>(
                    change.FlowName,
                    new KeyValuePair<string, JToken>(change.NewKey, value)));
            }

            foreach (KeyValuePair<string, KeyValuePair<string, JToken>> item in pending)
            {
                JObject nodesObject;
                if (!TryGetLayoutNodesObject(extensions, item.Key, out nodesObject))
                {
                    continue;
                }

                if (nodesObject.Property(item.Value.Key) == null)
                {
                    nodesObject[item.Value.Key] = item.Value.Value;
                }
            }
        }

        private static bool TryGetLayoutNodesObject(Dictionary<string, JToken> extensions, string flowName, out JObject nodesObject)
        {
            nodesObject = null;
            if (extensions == null || string.IsNullOrEmpty(flowName))
            {
                return false;
            }

            JToken rootToken;
            if (!extensions.TryGetValue(ExtensionKey, out rootToken))
            {
                return false;
            }

            JObject root = rootToken as JObject;
            if (root == null)
            {
                return false;
            }

            JToken flowsToken;
            if (!root.TryGetValue("flows", out flowsToken))
            {
                return false;
            }

            JObject flows = flowsToken as JObject;
            if (flows == null)
            {
                return false;
            }

            JObject flowObject = flows[flowName] as JObject;
            if (flowObject == null)
            {
                return false;
            }

            nodesObject = flowObject["nodes"] as JObject;
            return nodesObject != null;
        }

        /// <summary>
        /// 校验 extensions["studio.layout"] 的结构与数值边界（版本、对象层级、有限坐标、zoom &gt; 0、布尔折叠）；
        /// 未知扩展键与布局内未知字段忽略并保留。读写与迁移入口统一调用。
        /// </summary>
        internal static void ValidateExtensions(IDictionary<string, JToken> extensions)
        {
            if (extensions == null)
            {
                return;
            }

            JToken token;
            if (!extensions.TryGetValue(ExtensionKey, out token) || token == null)
            {
                return;
            }

            JObject root = token as JObject;
            if (root == null)
            {
                throw new InvalidDataException("studio.layout 扩展必须为 JSON 对象。");
            }

            JToken versionToken;
            if (root.TryGetValue("version", out versionToken) && versionToken != null && versionToken.Type != JTokenType.Null)
            {
                if (versionToken.Type != JTokenType.Integer || (int)versionToken != LayoutVersion)
                {
                    throw new InvalidDataException("不支持的 studio.layout 版本：" + versionToken);
                }
            }

            JToken flowsToken;
            if (!root.TryGetValue("flows", out flowsToken) || flowsToken == null || flowsToken.Type == JTokenType.Null)
            {
                return;
            }

            JObject flows = flowsToken as JObject;
            if (flows == null)
            {
                throw new InvalidDataException("studio.layout.flows 必须为 JSON 对象。");
            }

            foreach (JProperty flowProperty in flows.Properties())
            {
                if (flowProperty.Value == null || flowProperty.Value.Type == JTokenType.Null)
                {
                    continue;
                }

                JObject flowObject = flowProperty.Value as JObject;
                if (flowObject == null)
                {
                    throw new InvalidDataException("studio.layout.flows." + flowProperty.Name + " 必须为 JSON 对象。");
                }

                JToken viewportToken;
                if (flowObject.TryGetValue("viewport", out viewportToken) && viewportToken != null && viewportToken.Type != JTokenType.Null)
                {
                    JObject viewportObject = viewportToken as JObject;
                    if (viewportObject == null)
                    {
                        throw new InvalidDataException("studio.layout.flows." + flowProperty.Name + ".viewport 必须为 JSON 对象。");
                    }

                    ReadFiniteNumber(viewportObject, "offsetX", 0.0);
                    ReadFiniteNumber(viewportObject, "offsetY", 0.0);
                    if (ReadFiniteNumber(viewportObject, "zoom", 1.0) <= 0.0)
                    {
                        throw new InvalidDataException("studio.layout.flows." + flowProperty.Name + ".viewport.zoom 必须大于 0。");
                    }
                }

                JToken nodesToken;
                if (flowObject.TryGetValue("nodes", out nodesToken) && nodesToken != null && nodesToken.Type != JTokenType.Null)
                {
                    JObject nodesObject = nodesToken as JObject;
                    if (nodesObject == null)
                    {
                        throw new InvalidDataException("studio.layout.flows." + flowProperty.Name + ".nodes 必须为 JSON 对象。");
                    }

                    foreach (JProperty nodeProperty in nodesObject.Properties())
                    {
                        if (nodeProperty.Value == null || nodeProperty.Value.Type == JTokenType.Null)
                        {
                            continue;
                        }

                        JObject nodeObject = nodeProperty.Value as JObject;
                        if (nodeObject == null)
                        {
                            throw new InvalidDataException(
                                "studio.layout.flows." + flowProperty.Name + ".nodes." + nodeProperty.Name + " 必须为 JSON 对象。");
                        }

                        ReadFiniteNumber(nodeObject, "x", 0.0);
                        ReadFiniteNumber(nodeObject, "y", 0.0);
                        ReadBoolean(nodeObject, "collapsed", false);
                    }
                }
            }
        }

        private static ProjectNode FindNode<TStation>(ProjectFlow<TStation> flow, string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
            {
                return null;
            }

            foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
            {
                if (string.Equals(node.Id, nodeId, StringComparison.Ordinal))
                {
                    return node;
                }
            }

            return null;
        }

        private static JObject GetOrCreateLayoutRoot<TStation>(ProjectDocument<TStation> document)
        {
            if (document.Extensions == null)
            {
                document.Extensions = new Dictionary<string, JToken>(StringComparer.Ordinal);
            }

            JToken token;
            if (document.Extensions.TryGetValue(ExtensionKey, out token) && token != null)
            {
                JObject existing = token as JObject;
                if (existing == null)
                {
                    throw new InvalidDataException("studio.layout 扩展必须为 JSON 对象。");
                }

                EnsureVersion(existing);
                return existing;
            }

            var created = new JObject
            {
                ["version"] = LayoutVersion,
                ["flows"] = new JObject()
            };
            document.Extensions[ExtensionKey] = created;
            return created;
        }

        private static bool TryGetLayoutRoot(Dictionary<string, JToken> extensions, out JObject root)
        {
            root = null;
            if (extensions == null)
            {
                return false;
            }

            JToken token;
            if (!extensions.TryGetValue(ExtensionKey, out token) || token == null)
            {
                return false;
            }

            root = token as JObject;
            if (root == null)
            {
                throw new InvalidDataException("studio.layout 扩展必须为 JSON 对象。");
            }

            JToken versionToken;
            if (root.TryGetValue("version", out versionToken) && versionToken != null && versionToken.Type != JTokenType.Null)
            {
                if (versionToken.Type != JTokenType.Integer || (int)versionToken != LayoutVersion)
                {
                    throw new InvalidDataException("不支持的 studio.layout 版本：" + versionToken);
                }
            }

            return true;
        }

        private static void EnsureVersion(JObject root)
        {
            JToken versionToken;
            if (root.TryGetValue("version", out versionToken) && versionToken != null && versionToken.Type != JTokenType.Null)
            {
                if (versionToken.Type != JTokenType.Integer || (int)versionToken != LayoutVersion)
                {
                    throw new InvalidDataException("不支持的 studio.layout 版本：" + versionToken);
                }
            }
            else
            {
                root["version"] = LayoutVersion;
            }
        }

        private static JObject GetOrCreateChildObject(JObject parent, string key)
        {
            JToken token;
            if (parent.TryGetValue(key, out token) && token != null && token.Type != JTokenType.Null)
            {
                JObject existing = token as JObject;
                if (existing == null)
                {
                    throw new InvalidDataException("studio.layout 的 " + key + " 必须为 JSON 对象。");
                }

                return existing;
            }

            var created = new JObject();
            parent[key] = created;
            return created;
        }

        private static JObject GetOrCreateChildObject(JObject parent, string key, string childKey)
        {
            JObject child = GetOrCreateChildObject(parent, key);
            return GetOrCreateChildObject(child, childKey);
        }

        private static JObject TryGetChildObject(JObject parent, string key, string childKey)
        {
            JToken token;
            if (!parent.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null)
            {
                return null;
            }

            JObject child = token as JObject;
            if (child == null)
            {
                throw new InvalidDataException("studio.layout 的 " + key + " 必须为 JSON 对象。");
            }

            if (childKey == null)
            {
                return child;
            }

            JToken nested;
            if (!child.TryGetValue(childKey, out nested) || nested == null || nested.Type == JTokenType.Null)
            {
                return null;
            }

            JObject nestedObject = nested as JObject;
            if (nestedObject == null)
            {
                throw new InvalidDataException("studio.layout 的 " + key + "." + childKey + " 必须为 JSON 对象。");
            }

            return nestedObject;
        }

        private static double ReadFiniteNumber(JObject target, string key, double defaultValue)
        {
            JToken token;
            if (!target.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null)
            {
                return defaultValue;
            }

            if (token.Type != JTokenType.Float && token.Type != JTokenType.Integer)
            {
                throw new InvalidDataException("studio.layout 字段 " + key + " 必须为数值。");
            }

            double value = token.Value<double>();
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new InvalidDataException("studio.layout 字段 " + key + " 必须为有限数值。");
            }

            return value;
        }

        private static bool ReadBoolean(JObject target, string key, bool defaultValue)
        {
            JToken token;
            if (!target.TryGetValue(key, out token) || token == null || token.Type == JTokenType.Null)
            {
                return defaultValue;
            }

            if (token.Type != JTokenType.Boolean)
            {
                throw new InvalidDataException("studio.layout 字段 " + key + " 必须为布尔值。");
            }

            return token.Value<bool>();
        }

        private static void RequireFinite(double value, string name)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new ArgumentOutOfRangeException(name, "数值必须为有限数。");
            }
        }
    }
}
