using System;
using System.Collections.Generic;
using System.Linq;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// 节点编辑测试夹具：节点 ID 模式（schemaVersion 3）文档、顶层与嵌套条件子树节点、跨流程节点及合法 studio.layout。
    /// </summary>
    internal static class NodeEditTestFixtures
    {
        public const string Flow1Name = "流程1";
        public const string Flow2Name = "流程2";

        /// <summary>构造带布局/视口且已通过严格读写往返的通用 v3 文档。</summary>
        public static ProjectDocument<JObject> BuildDocument(bool withLayout = true)
        {
            ProjectDocument<JObject> document = BuildRawDocument();
            if (withLayout)
            {
                ProjectFlow<JObject> flow1 = Flow(document, Flow1Name);
                ProjectFlow<JObject> flow2 = Flow(document, Flow2Name);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0001", 10.0, 20.0);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0002", 100.0, 200.0, true);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0003", 300.0, 400.0);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0004", 500.0, 600.0);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0005", 700.0, 800.0);
                StudioLayoutService.SetNodeLayout(document, flow1, "n_0006", 900.0, 1000.0);
                StudioLayoutService.SetNodeLayout(document, flow2, "n_0007", 1.0, 2.0);
                StudioLayoutService.SetNodeLayout(document, flow2, "n_0008", 3.0, 4.0);
                StudioLayoutService.SetViewport(document, flow1, 5.0, -6.0, 1.25);
                StudioLayoutService.SetViewport(document, flow2, 0.0, 0.0, 1.0);
            }

            return ProjectJson.Read<JObject>(ProjectJson.Write(document));
        }

        /// <summary>构造原始 v3 文档（尚未往返校验，未附加身份快照）。</summary>
        public static ProjectDocument<JObject> BuildRawDocument()
        {
            var document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Metadata = new ProjectMetadata { Name = "节点编辑测试工程" };

            var flow1 = new ProjectFlow<JObject> { Name = Flow1Name };
            flow1.Nodes.Add(CameraNode("n_0001", "图像源"));
            flow1.Nodes.Add(MatchingNode("n_0002", "匹配1", "@n_0001:Image", "匹配1"));
            flow1.Nodes.Add(MatchingNode("n_0003", "匹配2", "@n_0002:Image", "匹配2"));
            flow1.Nodes.Add(DataComputeNode("n_0004", "计算1", "@n_0002:Score + 1"));
            var condition = new ConditionBlockNode
            {
                Id = "n_0005",
                ToolTypeId = ToolTypeIds.Condition,
                Name = "条件1",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = "@n_0004:Result",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "0"
                }
            };
            condition.Then.Add(DataComputeNode("n_0006", "内层计算", "@n_0005:Result + @n_0001:Width"));
            flow1.Nodes.Add(condition);

            var flow2 = new ProjectFlow<JObject> { Name = Flow2Name };
            flow2.Nodes.Add(CameraNode("n_0007", "第二源"));
            flow2.Nodes.Add(MatchingNode("n_0008", "第二匹配", "@n_0007:Image", "第二匹配"));

            document.Flows.Add(flow1);
            document.Flows.Add(flow2);
            return document;
        }

        public static ProjectFlow<JObject> Flow(ProjectDocument<JObject> document, string name = Flow1Name)
        {
            return document.Flows.First(flow => string.Equals(flow.Name, name, StringComparison.Ordinal));
        }

        public static ProjectNode Node(ProjectDocument<JObject> document, string nodeId, string flowName = Flow1Name)
        {
            return FlowNodeIdentity.WalkNodes(Flow(document, flowName).Nodes)
                .First(node => string.Equals(node.Id, nodeId, StringComparison.Ordinal));
        }

        public static string Snapshot(ProjectDocument<JObject> document)
        {
            return ProjectJson.Write(document);
        }

        private static ProjectNode CameraNode(string id, string name)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Camera,
                Name = name,
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像"
                }
            };
        }

        private static ProjectNode MatchingNode(string id, string name, string imageReference, string roiPrefix)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Matching,
                Name = name,
                Parameters = new JObject
                {
                    ["mImages"] = imageReference,
                    ["mMinScore"] = 0.5,
                    ["mRoiList"] = new JObject
                    {
                        [roiPrefix + "Search"] = new JObject
                        {
                            ["row1"] = 0.0,
                            ["col1"] = 0.0,
                            ["row2"] = 10.0,
                            ["col2"] = 10.0
                        },
                        [roiPrefix + "Templet"] = new JObject
                        {
                            ["row1"] = 1.0,
                            ["col1"] = 1.0,
                            ["row2"] = 9.0,
                            ["col2"] = 9.0
                        }
                    }
                }
            };
        }

        private static ProjectNode DataComputeNode(string id, string name, string expression)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = name,
                Parameters = new JObject
                {
                    ["expression"] = expression
                }
            };
        }
    }
}
