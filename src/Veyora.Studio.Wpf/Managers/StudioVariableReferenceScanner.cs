using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 流程变量引用影响扫描器（纯静态只读、递归全树、零副作用）：
    /// 递归扫描当前流程全部节点（含 <see cref="ConditionBlockNode.Then"/>/<see cref="ConditionBlockNode.Else"/> 与
    /// <see cref="LoopBlockNode.Body"/>）中的变量引用：
    /// ① 所有参数字符串（链接字段、<c>DataCompute.expression</c> 等）中的 <c>$varName</c>；
    /// ② <c>Assign.target</c>（赋值目标）；
    /// ③ <c>DataCompute.output</c>（计算输出变量）。
    /// 返回受影响节点、分支路径、字段路径与原始引用文本；绝不修改任何节点参数。
    /// </summary>
    public static class StudioVariableReferenceScanner
    {
        private static readonly string[] AssignTargetKeys = { "target", "variable", "varName" };
        private static readonly string[] DataComputeOutputKeys = { "output", "outputVariable", "target" };
        private static readonly IReadOnlyList<string> EmptyLines =
            new ReadOnlyCollection<string>(new List<string>());

        /// <summary>扫描全部变量引用（按节点深度优先遍历顺序，去重完全相同的节点/字段/原始文本重复项）。</summary>
        public static IReadOnlyList<VariableReferenceUsage> Scan(IReadOnlyList<ProjectNode> nodes)
        {
            var results = new List<VariableReferenceUsage>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (nodes != null)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    WalkNode(nodes[i], string.Empty, results, seen);
                }
            }

            return new ReadOnlyCollection<VariableReferenceUsage>(results);
        }

        /// <summary>扫描指定变量的全部引用（Ordinal 精确匹配变量名）。</summary>
        public static IReadOnlyList<VariableReferenceUsage> ScanVariable(IReadOnlyList<ProjectNode> nodes, string variableName)
        {
            var matched = new List<VariableReferenceUsage>();
            if (!string.IsNullOrEmpty(variableName))
            {
                foreach (VariableReferenceUsage usage in Scan(nodes))
                {
                    if (string.Equals(usage.VariableName, variableName, StringComparison.Ordinal))
                    {
                        matched.Add(usage);
                    }
                }
            }

            return new ReadOnlyCollection<VariableReferenceUsage>(matched);
        }

        /// <summary>把引用清单格式化为逐行展示文本（节点 · 字段路径 · 原始引用）。</summary>
        public static IReadOnlyList<string> DescribeUsages(IEnumerable<VariableReferenceUsage> usages)
        {
            if (usages == null)
            {
                return EmptyLines;
            }

            var lines = new List<string>();
            foreach (VariableReferenceUsage usage in usages)
            {
                if (usage != null)
                {
                    lines.Add(usage.DisplayText);
                }
            }

            return new ReadOnlyCollection<string>(lines);
        }

        private static void WalkNode(
            ProjectNode node,
            string branchPath,
            List<VariableReferenceUsage> results,
            HashSet<string> seen)
        {
            if (node == null)
            {
                return;
            }

            string nodeName = node.Name ?? string.Empty;
            string nodeId = node.Id ?? string.Empty;
            string toolTypeId = node.ToolTypeId ?? string.Empty;

            if (node.Parameters != null)
            {
                string specialKey = null;
                VariableReferenceKind specialKind = VariableReferenceKind.VariableToken;
                if (string.Equals(toolTypeId, ToolTypeIds.Assign, StringComparison.Ordinal))
                {
                    specialKey = FindFirstStringKey(node.Parameters, AssignTargetKeys);
                    specialKind = VariableReferenceKind.AssignTarget;
                }
                else if (string.Equals(toolTypeId, ToolTypeIds.DataCompute, StringComparison.Ordinal))
                {
                    specialKey = FindFirstStringKey(node.Parameters, DataComputeOutputKeys);
                    specialKind = VariableReferenceKind.DataComputeOutput;
                }

                if (specialKey != null)
                {
                    string rawTarget = (((string)node.Parameters[specialKey]) ?? string.Empty).Trim();
                    if (rawTarget.Length > 0)
                    {
                        AddUsage(
                            results,
                            seen,
                            new VariableReferenceUsage(
                                rawTarget,
                                nodeName,
                                nodeId,
                                toolTypeId,
                                branchPath,
                                "Parameters." + specialKey,
                                rawTarget,
                                specialKind));
                    }
                }

                foreach (JProperty property in node.Parameters.Properties())
                {
                    if (specialKey != null && string.Equals(property.Name, specialKey, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    ScanToken(
                        property.Value,
                        "Parameters." + property.Name,
                        nodeName,
                        nodeId,
                        toolTypeId,
                        branchPath,
                        results,
                        seen);
                }
            }

            ConditionBlockNode condition = node as ConditionBlockNode;
            if (condition != null)
            {
                WalkBranch(condition.Then, "Then", nodeName, branchPath, results, seen);
                WalkBranch(condition.Else, "Else", nodeName, branchPath, results, seen);
                return;
            }

            LoopBlockNode loop = node as LoopBlockNode;
            if (loop != null)
            {
                WalkBranch(loop.Body, "Body", nodeName, branchPath, results, seen);
            }
        }

        private static void WalkBranch(
            List<ProjectNode> children,
            string branchName,
            string containerName,
            string parentPath,
            List<VariableReferenceUsage> results,
            HashSet<string> seen)
        {
            if (children == null)
            {
                return;
            }

            for (int i = 0; i < children.Count; i++)
            {
                string prefix = parentPath.Length == 0 ? string.Empty : parentPath + "/";
                string childPath = prefix + containerName + "." + branchName + "[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                WalkNode(children[i], childPath, results, seen);
            }
        }

        private static void ScanToken(
            JToken token,
            string fieldPath,
            string nodeName,
            string nodeId,
            string toolTypeId,
            string branchPath,
            List<VariableReferenceUsage> results,
            HashSet<string> seen)
        {
            if (token == null)
            {
                return;
            }

            JValue value = token as JValue;
            if (value != null)
            {
                if (value.Type == JTokenType.String)
                {
                    string text = (string)value.Value;
                    ExtractVariableTokens(
                        text,
                        delegate (string variableName, string rawText)
                        {
                            AddUsage(
                                results,
                                seen,
                                new VariableReferenceUsage(
                                    variableName,
                                    nodeName,
                                    nodeId,
                                    toolTypeId,
                                    branchPath,
                                    fieldPath,
                                    rawText,
                                    VariableReferenceKind.VariableToken));
                        });
                }

                return;
            }

            JObject nestedObject = token as JObject;
            if (nestedObject != null)
            {
                foreach (JProperty property in nestedObject.Properties())
                {
                    ScanToken(
                        property.Value,
                        fieldPath + "." + property.Name,
                        nodeName,
                        nodeId,
                        toolTypeId,
                        branchPath,
                        results,
                        seen);
                }

                return;
            }

            JArray array = token as JArray;
            if (array != null)
            {
                for (int i = 0; i < array.Count; i++)
                {
                    ScanToken(
                        array[i],
                        fieldPath + "[" + i.ToString(CultureInfo.InvariantCulture) + "]",
                        nodeName,
                        nodeId,
                        toolTypeId,
                        branchPath,
                        results,
                        seen);
                }
            }
        }

        private static void ExtractVariableTokens(string text, Action<string, string> onFound)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            int index = 0;
            while (index < text.Length)
            {
                char current = text[index];
                if (current == '\'' || current == '"')
                {
                    // 表达式中的引号文本是字面量，运行时不会解析其中的 $变量名。
                    index = SkipQuotedLiteral(text, index);
                    continue;
                }

                if (current == '$')
                {
                    int start = index + 1;
                    if (start < text.Length && StudioVariableNameRules.IsValidStartChar(text[start]))
                    {
                        int end = start + 1;
                        while (end < text.Length && StudioVariableNameRules.IsValidPartChar(text[end]))
                        {
                            end++;
                        }

                        onFound(text.Substring(start, end - start), text.Substring(index, end - index));
                        index = end;
                        continue;
                    }
                }

                index++;
            }
        }

        private static int SkipQuotedLiteral(string text, int quoteIndex)
        {
            char quote = text[quoteIndex];
            int index = quoteIndex + 1;
            while (index < text.Length)
            {
                char ch = text[index];
                if (ch == '\\' && index + 1 < text.Length)
                {
                    index += 2;
                    continue;
                }

                index++;
                if (ch == quote)
                {
                    break;
                }
            }

            return index;
        }

        private static string FindFirstStringKey(JObject parameters, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                JToken token;
                if (parameters.TryGetValue(keys[i], out token) && token != null && token.Type == JTokenType.String)
                {
                    return keys[i];
                }
            }

            return null;
        }

        private static void AddUsage(
            List<VariableReferenceUsage> results,
            HashSet<string> seen,
            VariableReferenceUsage usage)
        {
            string key = string.Join(
                "\u001F",
                usage.NodeName,
                usage.BranchPath,
                usage.FieldPath,
                usage.VariableName,
                usage.Kind.ToString(),
                usage.RawText);
            if (seen.Add(key))
            {
                results.Add(usage);
            }
        }
    }
}
