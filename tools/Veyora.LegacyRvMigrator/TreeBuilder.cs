using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Veyora.Flow;
using Veyora.Station6418.Domain;

namespace Veyora.LegacyRvMigrator
{
    /// <summary>栈中只保存尚未闭合的块，结束标记不能跨过另一种块。</summary>
    public sealed class TreeBuilder
    {
        private readonly Stack<(ProjectNode Block, List<ProjectNode> Parent)> _blocks =
            new Stack<(ProjectNode, List<ProjectNode>)>();

        private List<ProjectNode> _current;

        public TreeBuilder(ProjectFlow<StationData> flow)
        {
            _current = flow.Nodes;
        }

        public ProjectNode Add(string kind, string name, bool enabled, JObject parameters)
        {
            ProjectNode block = _blocks.Count == 0 ? null : _blocks.Peek().Block;
            ProjectNode node;
            switch (kind)
            {
                case "IFElse":
                    if (!(block is ConditionBlockNode branch) || branch.ElseMarker != null)
                    {
                        throw new InvalidDataException($"孤立或重复的 IFElse {name}");
                    }
                    branch.ElseMarker = new BranchInfo { Name = name, IsEnabled = enabled, Parameters = parameters };
                    _current = branch.Else;
                    return null;
                case "IFEnd":
                case "ForEnd":
                    if (block == null || (kind == "IFEnd") != (block is ConditionBlockNode))
                    {
                        throw new InvalidDataException($"结束标记不匹配 {kind} {name}");
                    }
                    _current = _blocks.Pop().Parent;
                    return null;
                case "IF":
                    node = new ConditionBlockNode();
                    break;
                case "For":
                    node = new LoopBlockNode();
                    break;
                default:
                    if (!ToolTypeIds.IsLegacySchemaV1Kind(kind)
                        || string.Equals(kind, ToolTypeIds.Condition, StringComparison.Ordinal)
                        || string.Equals(kind, ToolTypeIds.Loop, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"未知模块 {kind} {name}");
                    }
                    node = new ProjectNode { ToolTypeId = kind };
                    break;
            }
            node.Name = name;
            node.IsEnabled = enabled;
            node.Parameters = parameters;
            _current.Add(node);
            if (node is ConditionBlockNode condition)
            {
                _blocks.Push((node, _current));
                _current = condition.Then;
            }
            else if (node is LoopBlockNode loop)
            {
                _blocks.Push((node, _current));
                _current = loop.Body;
            }
            return node;
        }

        public void Finish()
        {
            if (_blocks.Count != 0)
            {
                throw new InvalidDataException($"缺少结束标记 {_blocks.Peek().Block.Name}");
            }
        }
    }
}
