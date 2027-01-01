using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

using Newtonsoft.Json.Linq;

namespace Veyora.Flow
{
    /// <summary>单个引用字段的迁移/校验路径与值变化记录。</summary>
    public sealed class NodeReferenceRewrite
    {
        /// <summary>初始化重写记录。</summary>
        public NodeReferenceRewrite(string nodeId, string nodeName, string path, string oldValue, string newValue)
        {
            NodeId = nodeId ?? string.Empty;
            NodeName = nodeName ?? string.Empty;
            Path = path ?? string.Empty;
            OldValue = oldValue ?? string.Empty;
            NewValue = newValue ?? string.Empty;
        }

        /// <summary>发生变化的节点 ID。</summary>
        public string NodeId { get; }

        /// <summary>发生变化的节点显示名。</summary>
        public string NodeName { get; }

        /// <summary>参数或工站字段路径，如 <c>Parameters.expression</c>。</summary>
        public string Path { get; }

        /// <summary>改写前文本。</summary>
        public string OldValue { get; }

        /// <summary>改写后文本。</summary>
        public string NewValue { get; }
    }

    /// <summary>引用文本转换失败，携带显式错误码，由迁移聚合为失败而不部分修改文档。</summary>
    internal sealed class NodeReferenceTextException : Exception
    {
        internal NodeReferenceTextException(string errorCode, string message)
            : base(message)
        {
            ErrorCode = errorCode ?? "NODE_REF_INVALID";
        }

        internal string ErrorCode { get; }
    }

    internal interface IReferenceTextTransformer
    {
        string TransformLink(string rawValue, string parameterPath);

        string TransformExpression(string rawExpression, string parameterPath);
    }

    internal enum NodeReferenceFieldKind
    {
        Link = 0,
        Expression = 1
    }

    internal sealed class NodeReferenceFieldSpec
    {
        internal NodeReferenceFieldSpec(NodeReferenceFieldKind kind, params string[] keys)
        {
            Kind = kind;
            Keys = keys;
        }

        internal NodeReferenceFieldKind Kind { get; }

        internal string[] Keys { get; }
    }

    internal sealed class ToolReferenceSpec
    {
        internal ToolReferenceSpec()
        {
            Fields = new List<NodeReferenceFieldSpec>();
            LegacyOperationKeys = new List<string>();
        }

        internal List<NodeReferenceFieldSpec> Fields { get; }

        internal List<string> LegacyOperationKeys { get; }
    }

    /// <summary>
    /// 内建工具的引用字段白名单与结构化迁移/校验辅助：仅处理已知引用位置与表达式词法 token，
    /// 不做全局文本替换；未知工具参数保持原样。6418 工站配置引用由扩展层迁移。
    /// </summary>
    internal static class NodeReferenceSchema
    {
        private static readonly Dictionary<string, ToolReferenceSpec> Specs = BuildSpecs();

        internal static bool TryGetSpec(string toolTypeId, out ToolReferenceSpec spec)
        {
            spec = null;
            return !string.IsNullOrEmpty(toolTypeId) && Specs.TryGetValue(toolTypeId, out spec);
        }

        /// <summary>判断字符串是否为旧工程未配置链接的占位文本。</summary>
        internal static bool IsUnconfiguredLink(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            string trimmed = value.Trim();
            return string.Equals(trimmed, "数据链接", StringComparison.Ordinal)
                || string.Equals(trimmed, "链接数据", StringComparison.Ordinal);
        }

        /// <summary>按工具字段白名单转换节点参数副本，返回新 JObject（不修改入参）。</summary>
        internal static JObject TransformNodeParameters(
            ProjectNode node,
            string assignedNodeId,
            IReferenceTextTransformer transformer,
            List<NodeReferenceRewrite> records,
            List<string> errors)
        {
            JObject source = node.Parameters ?? new JObject();
            JObject clone = (JObject)source.DeepClone();
            ToolReferenceSpec spec;
            if (!TryGetSpec(node.ToolTypeId, out spec) || transformer == null)
            {
                return clone;
            }

            string nodeId = assignedNodeId ?? node.Id ?? string.Empty;
            foreach (NodeReferenceFieldSpec field in spec.Fields)
            {
                foreach (string key in field.Keys)
                {
                    JToken token;
                    if (!clone.TryGetValue(key, out token))
                    {
                        continue;
                    }

                    JValue value = token as JValue;
                    if (value == null || value.Type != JTokenType.String)
                    {
                        continue;
                    }

                    string original = (string)value.Value;
                    string path = "Parameters." + key;
                    try
                    {
                        string transformed = field.Kind == NodeReferenceFieldKind.Expression
                            ? transformer.TransformExpression(original, path)
                            : transformer.TransformLink(original, path);
                        if (!string.Equals(original, transformed, StringComparison.Ordinal))
                        {
                            clone[key] = transformed;
                            if (records != null)
                            {
                                records.Add(new NodeReferenceRewrite(nodeId, node.Name, path, original, transformed));
                            }
                        }
                    }
                    catch (NodeReferenceTextException ex)
                    {
                        if (errors != null)
                        {
                            errors.Add(ex.ErrorCode + ": 节点 " + node.Name + " 的 " + path + " " + ex.Message);
                        }
                    }
                }
            }

            foreach (string operationsKey in spec.LegacyOperationKeys)
            {
                JToken token;
                if (!clone.TryGetValue(operationsKey, out token))
                {
                    continue;
                }

                JArray array = token as JArray;
                if (array == null)
                {
                    continue;
                }

                for (int i = 0; i < array.Count; i++)
                {
                    JObject entry = array[i] as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    TransformLegacyOperationField(entry, new[] { "Link1", "link1", "left" }, node, nodeId, assignedNodeId,
                        transformer, records, errors, "Parameters." + operationsKey + "[" + i + "].Link1");
                    TransformLegacyOperationField(entry, new[] { "Link2", "link2", "right" }, node, nodeId, assignedNodeId,
                        transformer, records, errors, "Parameters." + operationsKey + "[" + i + "].Link2");
                }
            }

            return clone;
        }

        private static void TransformLegacyOperationField(
            JObject entry,
            string[] keys,
            ProjectNode node,
            string nodeId,
            string assignedNodeId,
            IReferenceTextTransformer transformer,
            List<NodeReferenceRewrite> records,
            List<string> errors,
            string pathPrefix)
        {
            foreach (string key in keys)
            {
                JToken token;
                if (!entry.TryGetValue(key, out token))
                {
                    continue;
                }

                JValue value = token as JValue;
                if (value == null || value.Type != JTokenType.String)
                {
                    continue;
                }

                string original = (string)value.Value;
                try
                {
                    string transformed = transformer.TransformLink(original, pathPrefix);
                    if (!string.Equals(original, transformed, StringComparison.Ordinal))
                    {
                        entry[key] = transformed;
                        if (records != null)
                        {
                            records.Add(new NodeReferenceRewrite(nodeId, node.Name, pathPrefix, original, transformed));
                        }
                    }
                }
                catch (NodeReferenceTextException ex)
                {
                    if (errors != null)
                    {
                        errors.Add(ex.ErrorCode + ": 节点 " + node.Name + " 的 " + pathPrefix + " " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// v3 绑定前校验：旧名称引用、畸形引用与悬空 ID 引用均显式失败，不静默错绑。
        /// 带节点 ID 但未 Attach 的节点（快照为空）仍执行语法与旧名称拒绝校验（不查 ID 存在性）；
        /// 运行期覆盖注入的链接/表达式字段同样按白名单校验。
        /// </summary>
        internal static void ValidateNodeReferences(ProjectNode node, FlowRunOverrides overrides = null)
        {
            if (node == null)
            {
                return;
            }

            NodeIdentitySnapshot snapshot = node.IdentitySnapshot;
            bool idMode = (snapshot != null && snapshot.IsIdMode) || !string.IsNullOrEmpty(node.Id);
            ToolReferenceSpec spec;
            if (!idMode || !TryGetSpec(node.ToolTypeId, out spec))
            {
                return;
            }

            ValidateParameterObject(node, snapshot, node.Parameters, "Parameters.");
            if (overrides == null || overrides.NodeParameterOverrides == null)
            {
                return;
            }

            IReadOnlyDictionary<string, object> nodeOverrides;
            if (!overrides.NodeParameterOverrides.TryGetValue(node.Name ?? string.Empty, out nodeOverrides) || nodeOverrides == null)
            {
                return;
            }

            foreach (NodeReferenceFieldSpec field in spec.Fields)
            {
                foreach (string key in field.Keys)
                {
                    object rawObject;
                    if (!nodeOverrides.TryGetValue(key, out rawObject))
                    {
                        continue;
                    }

                    string raw = rawObject as string;
                    if (raw == null)
                    {
                        continue;
                    }

                    string path = "Overrides." + key;
                    if (field.Kind == NodeReferenceFieldKind.Expression)
                    {
                        ValidateExpression(node, snapshot, raw, path);
                    }
                    else
                    {
                        ValidateLinkText(node, snapshot, raw, path);
                    }
                }
            }

            foreach (string operationsKey in spec.LegacyOperationKeys)
            {
                object rawObject;
                if (!nodeOverrides.TryGetValue(operationsKey, out rawObject))
                {
                    continue;
                }

                JArray array = rawObject as JArray;
                if (array == null)
                {
                    continue;
                }

                for (int i = 0; i < array.Count; i++)
                {
                    JObject entry = array[i] as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    ValidateLegacyOperationFields(node, snapshot, entry, new[] { "Link1", "link1", "left" }, "Overrides." + operationsKey + "[" + i + "].Link1");
                    ValidateLegacyOperationFields(node, snapshot, entry, new[] { "Link2", "link2", "right" }, "Overrides." + operationsKey + "[" + i + "].Link2");
                }
            }
        }

        private static void ValidateParameterObject(ProjectNode node, NodeIdentitySnapshot snapshot, JObject parameters, string pathPrefix)
        {
            if (parameters == null)
            {
                return;
            }

            ToolReferenceSpec spec;
            if (!TryGetSpec(node.ToolTypeId, out spec))
            {
                return;
            }

            foreach (NodeReferenceFieldSpec field in spec.Fields)
            {
                foreach (string key in field.Keys)
                {
                    JToken token;
                    if (!parameters.TryGetValue(key, out token))
                    {
                        continue;
                    }

                    JValue value = token as JValue;
                    if (value == null || value.Type != JTokenType.String)
                    {
                        continue;
                    }

                    string raw = (string)value.Value;
                    string path = pathPrefix + key;
                    if (field.Kind == NodeReferenceFieldKind.Expression)
                    {
                        ValidateExpression(node, snapshot, raw, path);
                    }
                    else
                    {
                        ValidateLinkText(node, snapshot, raw, path);
                    }
                }
            }

            foreach (string operationsKey in spec.LegacyOperationKeys)
            {
                JToken token;
                if (!parameters.TryGetValue(operationsKey, out token))
                {
                    continue;
                }

                JArray array = token as JArray;
                if (array == null)
                {
                    continue;
                }

                for (int i = 0; i < array.Count; i++)
                {
                    JObject entry = array[i] as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    ValidateLegacyOperationFields(node, snapshot, entry, new[] { "Link1", "link1", "left" }, pathPrefix + operationsKey + "[" + i + "].Link1");
                    ValidateLegacyOperationFields(node, snapshot, entry, new[] { "Link2", "link2", "right" }, pathPrefix + operationsKey + "[" + i + "].Link2");
                }
            }
        }

        private static void ValidateLegacyOperationFields(
            ProjectNode node,
            NodeIdentitySnapshot snapshot,
            JObject entry,
            string[] keys,
            string path)
        {
            foreach (string key in keys)
            {
                JToken token;
                if (!entry.TryGetValue(key, out token))
                {
                    continue;
                }

                JValue value = token as JValue;
                if (value != null && value.Type == JTokenType.String)
                {
                    ValidateLinkText(node, snapshot, (string)value.Value, path);
                }
            }
        }

        private static void ValidateExpression(ProjectNode node, NodeIdentitySnapshot snapshot, string raw, string path)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            TransformExpressionTokens(
                raw,
                delegate (string identifier)
                {
                    if (IsExpressionLinkToken(identifier))
                    {
                        ValidateLinkText(node, snapshot, identifier, path);
                    }

                    return identifier;
                },
                delegate (string inner)
                {
                    if (IsExpressionLinkToken(inner))
                    {
                        ValidateLinkText(node, snapshot, inner, path);
                    }

                    return inner;
                });
        }

        private static bool IsExpressionLinkToken(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                return false;
            }

            if (token[0] == '$')
            {
                return false;
            }

            return token.IndexOf(':') >= 0 || token[0] == NodeIds.ReferencePrefix;
        }

        private static void ValidateLinkText(ProjectNode node, NodeIdentitySnapshot snapshot, string raw, string path)
        {
            if (IsUnconfiguredLink(raw))
            {
                return;
            }

            string trimmed = raw.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '$')
            {
                return;
            }

            if (trimmed[0] == NodeIds.ReferencePrefix)
            {
                string id;
                string port;
                if (!NodeIds.TryParseIdReference(trimmed, out id, out port))
                {
                    throw new ParameterBindingException("PARAM_NODE_REF_INVALID",
                        "节点 " + node.Name + " 的 " + path + " 引用格式无效：" + raw + "（应为 @节点ID:端口）");
                }

                ProjectNode target;
                if (snapshot != null && !snapshot.TryGetById(id, out target))
                {
                    throw new ParameterBindingException("PARAM_NODE_REF_UNRESOLVED",
                        "节点 " + node.Name + " 的 " + path + " 引用的节点 ID 不存在：" + id + "（" + raw + "）");
                }

                return;
            }

            if (trimmed.IndexOf(':') >= 0)
            {
                throw new ParameterBindingException("PARAM_NODE_REF_NAME_FORBIDDEN",
                    "节点 " + node.Name + " 的 " + path + " 使用了 schemaVersion 3 禁止的旧名称引用：" + raw
                    + "；请升级迁移为 @节点ID:端口");
            }
        }

        /// <summary>按词法 token 转换表达式：函数名/变量/数字/普通文本保持原样，仅链接 token 交回调处理。</summary>
        internal static string TransformExpressionTokens(
            string expression,
            Func<string, string> transformIdentifier,
            Func<string, string> transformQuotedInner)
        {
            if (string.IsNullOrEmpty(expression))
            {
                return expression;
            }

            var builder = new StringBuilder(expression.Length + 16);
            int index = 0;
            while (index < expression.Length)
            {
                char current = expression[index];
                if (char.IsWhiteSpace(current))
                {
                    builder.Append(current);
                    index++;
                    continue;
                }

                if (current == '\'' || current == '"')
                {
                    int quoteStart = index;
                    char quote = current;
                    index++;
                    var inner = new StringBuilder();
                    bool escaped = false;
                    bool closed = false;
                    while (index < expression.Length)
                    {
                        char ch = expression[index];
                        if (ch == '\\' && index + 1 < expression.Length)
                        {
                            escaped = true;
                            inner.Append(expression[index + 1]);
                            index += 2;
                            continue;
                        }

                        if (ch == quote)
                        {
                            index++;
                            closed = true;
                            break;
                        }

                        inner.Append(ch);
                        index++;
                    }

                    if (!closed)
                    {
                        builder.Append(expression, quoteStart, expression.Length - quoteStart);
                        break;
                    }

                    string originalInner = inner.ToString();
                    string transformedInner = escaped || transformQuotedInner == null
                        ? originalInner
                        : (transformQuotedInner(originalInner) ?? originalInner);
                    if (escaped || string.Equals(originalInner, transformedInner, StringComparison.Ordinal))
                    {
                        builder.Append(expression, quoteStart, index - quoteStart);
                    }
                    else
                    {
                        builder.Append(quote).Append(transformedInner).Append(quote);
                    }

                    continue;
                }

                if (IsDigit(current) || (current == '.' && index + 1 < expression.Length && IsDigit(expression[index + 1])))
                {
                    int numberStart = index;
                    while (index < expression.Length && (IsDigit(expression[index]) || expression[index] == '.'))
                    {
                        index++;
                    }

                    if (index < expression.Length && (expression[index] == 'e' || expression[index] == 'E'))
                    {
                        int exponentMark = index;
                        index++;
                        if (index < expression.Length && (expression[index] == '+' || expression[index] == '-'))
                        {
                            index++;
                        }

                        int exponentDigits = index;
                        while (index < expression.Length && IsDigit(expression[index]))
                        {
                            index++;
                        }

                        if (index == exponentDigits)
                        {
                            index = exponentMark;
                        }
                    }

                    builder.Append(expression, numberStart, index - numberStart);
                    continue;
                }

                if (IsExpressionIdentifierStart(current))
                {
                    int identifierStart = index;
                    index++;
                    while (index < expression.Length && IsExpressionIdentifierPart(expression[index]))
                    {
                        index++;
                    }

                    string identifier = expression.Substring(identifierStart, index - identifierStart);
                    string transformedIdentifier = transformIdentifier == null
                        ? identifier
                        : (transformIdentifier(identifier) ?? identifier);
                    builder.Append(transformedIdentifier);
                    continue;
                }

                builder.Append(current);
                index++;
            }

            return builder.ToString();
        }

        /// <summary>枚举表达式里的链接形态 token（旧名称链接或 @ID:端口），供引用影响扫描使用。</summary>
        internal static List<string> EnumerateExpressionLinkTokens(string expression)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(expression))
            {
                return tokens;
            }

            TransformExpressionTokens(
                expression,
                delegate (string identifier)
                {
                    if (IsExpressionLinkToken(identifier))
                    {
                        tokens.Add(identifier);
                    }

                    return identifier;
                },
                delegate (string inner)
                {
                    if (IsExpressionLinkToken(inner))
                    {
                        tokens.Add(inner);
                    }

                    return inner;
                });
            return tokens;
        }

        /// <summary>收集节点参数内指向目标节点的全部引用位置（结构化路径）。</summary>
        internal static void CollectNodeReferenceOccurrences(
            ProjectNode node,
            NodeIdentitySnapshot snapshot,
            string targetNodeId,
            List<NodeReferenceOccurrence> results)
        {
            ToolReferenceSpec spec;
            if (node == null || snapshot == null || !TryGetSpec(node.ToolTypeId, out spec) || node.Parameters == null)
            {
                return;
            }

            foreach (NodeReferenceFieldSpec field in spec.Fields)
            {
                foreach (string key in field.Keys)
                {
                    JToken token;
                    if (!node.Parameters.TryGetValue(key, out token))
                    {
                        continue;
                    }

                    JValue value = token as JValue;
                    if (value == null || value.Type != JTokenType.String)
                    {
                        continue;
                    }

                    string raw = (string)value.Value;
                    string path = "Parameters." + key;
                    if (field.Kind == NodeReferenceFieldKind.Expression)
                    {
                        foreach (string linkToken in EnumerateExpressionLinkTokens(raw))
                        {
                            AddOccurrence(node, snapshot, targetNodeId, linkToken, path, raw, results);
                        }
                    }
                    else
                    {
                        AddOccurrence(node, snapshot, targetNodeId, raw, path, raw, results);
                    }
                }
            }

            foreach (string operationsKey in spec.LegacyOperationKeys)
            {
                JToken token;
                if (!node.Parameters.TryGetValue(operationsKey, out token))
                {
                    continue;
                }

                JArray array = token as JArray;
                if (array == null)
                {
                    continue;
                }

                for (int i = 0; i < array.Count; i++)
                {
                    JObject entry = array[i] as JObject;
                    if (entry == null)
                    {
                        continue;
                    }

                    CollectLegacyOperationOccurrences(node, snapshot, targetNodeId, entry,
                        new[] { "Link1", "link1", "left" }, "Parameters." + operationsKey + "[" + i + "].Link1", results);
                    CollectLegacyOperationOccurrences(node, snapshot, targetNodeId, entry,
                        new[] { "Link2", "link2", "right" }, "Parameters." + operationsKey + "[" + i + "].Link2", results);
                }
            }
        }

        private static void CollectLegacyOperationOccurrences(
            ProjectNode node,
            NodeIdentitySnapshot snapshot,
            string targetNodeId,
            JObject entry,
            string[] keys,
            string path,
            List<NodeReferenceOccurrence> results)
        {
            foreach (string key in keys)
            {
                JToken token;
                if (!entry.TryGetValue(key, out token))
                {
                    continue;
                }

                JValue value = token as JValue;
                if (value != null && value.Type == JTokenType.String)
                {
                    string raw = (string)value.Value;
                    AddOccurrence(node, snapshot, targetNodeId, raw, path, raw, results);
                }
            }
        }

        private static void AddOccurrence(
            ProjectNode sourceNode,
            NodeIdentitySnapshot snapshot,
            string targetNodeId,
            string rawReference,
            string path,
            string fullRawValue,
            List<NodeReferenceOccurrence> results)
        {
            if (IsUnconfiguredLink(rawReference))
            {
                return;
            }

            string trimmed = rawReference.Trim();
            if (trimmed.Length == 0 || trimmed[0] == '$')
            {
                return;
            }

            int colon = trimmed.IndexOf(':');
            if (colon <= 0 || colon >= trimmed.Length - 1)
            {
                return;
            }

            string nodeToken = trimmed.Substring(0, colon).Trim();
            string port = trimmed.Substring(colon + 1).Trim();
            ProjectNode target = null;
            if (nodeToken.Length == 0 || port.Length == 0)
            {
                return;
            }

            if (nodeToken[0] == NodeIds.ReferencePrefix)
            {
                string id;
                string unusedPort;
                if (!NodeIds.TryParseIdReference(trimmed, out id, out unusedPort))
                {
                    return;
                }

                snapshot.TryGetById(id, out target);
            }
            else if (!snapshot.IsIdMode)
            {
                snapshot.TryGetByName(nodeToken, out target);
            }

            if (target == null)
            {
                return;
            }

            string resolvedTargetId = !string.IsNullOrEmpty(target.Id) ? target.Id : target.Name;
            if (!string.Equals(resolvedTargetId, targetNodeId, StringComparison.Ordinal))
            {
                return;
            }

            if (results != null)
            {
                results.Add(new NodeReferenceOccurrence(
                    sourceNode.Id ?? string.Empty,
                    sourceNode.Name,
                    path,
                    fullRawValue,
                    targetNodeId,
                    target.Name,
                    port));
            }
        }

        private static Dictionary<string, ToolReferenceSpec> BuildSpecs()
        {
            var specs = new Dictionary<string, ToolReferenceSpec>(StringComparer.Ordinal);

            ToolReferenceSpec camera = NewSpec();
            AddLink(camera, "mLikeDistCal", "distCalLink", "likeDistCal");
            AddLink(camera, "mLikeMeasCal", "measCalLink", "likeMeasCal");
            specs[ToolTypeIds.Camera] = camera;

            ToolReferenceSpec matching = NewSpec();
            AddLink(matching, "mImages", "image", "source", "imageLink");
            AddLink(matching, "mLinkRoi", "linkRoi");
            AddLink(matching, "mStarX", "startX", "starX");
            AddLink(matching, "mStarY", "startY", "starY");
            AddLink(matching, "mEndX", "endX");
            AddLink(matching, "mEndY", "endY");
            specs[ToolTypeIds.Matching] = matching;

            ToolReferenceSpec position = NewSpec();
            AddLink(position, "mImages", "image", "source");
            AddLink(position, "mCoordName", "coord", "coordName");
            AddLink(position, "mPositionX", "positionX");
            AddLink(position, "mPositionY", "positionY");
            AddLink(position, "mPositionPhi", "positionPhi");
            specs[ToolTypeIds.PositionCorrection] = position;

            ToolReferenceSpec measureCircle = NewSpec();
            AddLink(measureCircle, "mImages", "image", "source");
            AddLink(measureCircle, "mCoordName", "coord", "coordName");
            specs[ToolTypeIds.MeasureCircle] = measureCircle;

            ToolReferenceSpec buildPp = NewSpec();
            AddLink(buildPp, "mImages", "image", "source");
            AddLink(buildPp, "mPointX1", "pointX1", "x1");
            AddLink(buildPp, "mPointY1", "pointY1", "y1");
            AddLink(buildPp, "mPointX2", "pointX2", "x2");
            AddLink(buildPp, "mPointY2", "pointY2", "y2");
            specs[ToolTypeIds.BuildPp] = buildPp;

            ToolReferenceSpec createRoi = NewSpec();
            AddLink(createRoi, "mImages", "image", "source");
            AddLink(createRoi, "mCoordName", "coord", "coordName");
            AddLink(createRoi, "mCentreX", "centerX", "centreX");
            AddLink(createRoi, "mCentreY", "centerY", "centreY");
            specs[ToolTypeIds.CreateROI] = createRoi;

            ToolReferenceSpec luma = NewSpec();
            AddLink(luma, "mImages", "image", "source");
            AddLink(luma, "mRoi", "roi");
            specs[ToolTypeIds.LumaCheck] = luma;

            ToolReferenceSpec measureCalib = NewSpec();
            AddLink(measureCalib, "mImages", "image", "source");
            specs[ToolTypeIds.MeasureCalib] = measureCalib;

            ToolReferenceSpec calibCoord = NewSpec();
            AddLink(calibCoord, "mInputX", "inputX");
            AddLink(calibCoord, "mInputY", "inputY");
            specs[ToolTypeIds.CalibCoord] = calibCoord;

            ToolReferenceSpec affine = NewSpec();
            AddLink(affine, "mImages", "image", "source");
            AddLink(affine, "mFormX", "fromX");
            AddLink(affine, "mFormY", "fromY");
            AddLink(affine, "mFormR", "fromR");
            AddLink(affine, "mToX", "toX");
            AddLink(affine, "mToY", "toY");
            AddLink(affine, "mToR", "toR");
            AddLink(affine, "mMapPointX", "mapPointX");
            AddLink(affine, "mMapPointY", "mapPointY");
            specs[ToolTypeIds.AffineTransform] = affine;

            ToolReferenceSpec condition = NewSpec();
            AddLink(condition, "mFuncStr1", "left", "left1", "operand1", "source1");
            AddLink(condition, "mFuncData1", "right", "right1", "value", "value1");
            AddLink(condition, "mFuncStr2", "left2", "operand2", "source2");
            AddLink(condition, "mFuncData2", "right2", "value2");
            specs[ToolTypeIds.Condition] = condition;

            ToolReferenceSpec loop = NewSpec();
            AddLink(loop, "mStarStr", "start", "startExpression", "from");
            AddLink(loop, "mOverStr", "end", "endExpression", "to");
            specs[ToolTypeIds.Loop] = loop;

            ToolReferenceSpec assign = NewSpec();
            AddLink(assign, "value", "expression", "source");
            assign.LegacyOperationKeys.Add("mChar_Info");
            assign.LegacyOperationKeys.Add("operations");
            specs[ToolTypeIds.Assign] = assign;

            ToolReferenceSpec dataCompute = NewSpec();
            AddExpression(dataCompute, "expression", "formula", "expr");
            dataCompute.LegacyOperationKeys.Add("mChar_Info");
            dataCompute.LegacyOperationKeys.Add("operations");
            specs[ToolTypeIds.DataCompute] = dataCompute;

            ToolReferenceSpec delay = NewSpec();
            specs[ToolTypeIds.Delay] = delay;

            return specs;
        }

        private static ToolReferenceSpec NewSpec()
        {
            return new ToolReferenceSpec();
        }

        private static void AddLink(ToolReferenceSpec spec, params string[] keys)
        {
            spec.Fields.Add(new NodeReferenceFieldSpec(NodeReferenceFieldKind.Link, keys));
        }

        private static void AddExpression(ToolReferenceSpec spec, params string[] keys)
        {
            spec.Fields.Add(new NodeReferenceFieldSpec(NodeReferenceFieldKind.Expression, keys));
        }

        private static bool IsDigit(char ch)
        {
            return ch >= '0' && ch <= '9';
        }

        private static bool IsExpressionIdentifierStart(char ch)
        {
            return char.IsLetter(ch) || ch == '_' || ch == '$' || ch == NodeIds.ReferencePrefix;
        }

        private static bool IsExpressionIdentifierPart(char ch)
        {
            return char.IsLetterOrDigit(ch) || ch == '_' || ch == '$' || ch == ':' || ch == '.';
        }
    }

    /// <summary>节点引用出现位置（影响分析/删除预览）。</summary>
    public sealed class NodeReferenceOccurrence
    {
        /// <summary>初始化引用出现记录。</summary>
        public NodeReferenceOccurrence(
            string sourceNodeId,
            string sourceNodeName,
            string parameterPath,
            string rawReference,
            string targetNodeId,
            string targetNodeName,
            string port)
        {
            SourceNodeId = sourceNodeId ?? string.Empty;
            SourceNodeName = sourceNodeName ?? string.Empty;
            ParameterPath = parameterPath ?? string.Empty;
            RawReference = rawReference ?? string.Empty;
            TargetNodeId = targetNodeId ?? string.Empty;
            TargetNodeName = targetNodeName ?? string.Empty;
            Port = port ?? string.Empty;
        }

        /// <summary>引用来源节点 ID。</summary>
        public string SourceNodeId { get; }

        /// <summary>引用来源节点显示名。</summary>
        public string SourceNodeName { get; }

        /// <summary>参数字段或扩展字段路径。</summary>
        public string ParameterPath { get; }

        /// <summary>原始引用文本（表达式为完整字段文本，链接为链接文本）。</summary>
        public string RawReference { get; }

        /// <summary>目标节点 ID（legacy 流程为节点显示名）。</summary>
        public string TargetNodeId { get; }

        /// <summary>目标节点显示名。</summary>
        public string TargetNodeName { get; }

        /// <summary>引用端口名。</summary>
        public string Port { get; }
    }
}
