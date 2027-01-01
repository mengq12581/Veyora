using System;
using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editing.Links
{
    /// <summary>
    /// 手动连线重排服务实现（无状态、无 WPF 依赖、可单测）：
    /// 预检通过后在目标父容器内原位重排节点并刷新节点身份快照；
    /// 拒绝或应用异常时恢复原顺序并抛出 <see cref="StudioLinkEditException"/>，不留下部分修改。
    /// 契约与断线边界见 <see cref="IStudioLinkEditService"/>。
    /// </summary>
    public sealed class StudioLinkEditService : IStudioLinkEditService
    {
        /// <inheritdoc />
        public StudioLinkPrecheckResult Precheck(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            StudioLinkAnalysis analysis = StudioLinkOrderPlanner.Analyze(document, flow, fromNodeId, toNodeId);
            return analysis.Result;
        }

        /// <inheritdoc />
        public StudioLinkPlan Apply(
            ProjectDocument<JObject> document,
            ProjectFlow<JObject> flow,
            string fromNodeId,
            string toNodeId)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (flow == null)
            {
                throw new ArgumentNullException(nameof(flow));
            }

            StudioLinkAnalysis analysis = StudioLinkOrderPlanner.Analyze(document, flow, fromNodeId, toNodeId);
            StudioLinkPrecheckResult precheck = analysis.Result;
            if (!precheck.CanApply)
            {
                throw new StudioLinkEditException(precheck.ErrorCode, precheck.ErrorMessage, precheck);
            }

            StudioLinkPlan plan = precheck.Plan;
            if (plan.IsNoOp)
            {
                // 目标已紧随源节点之后：零修改返回，避免无意义脏状态或画布刷新。
                return plan;
            }

            List<ProjectNode> container = analysis.Container;
            var snapshot = new List<ProjectNode>(container);
            try
            {
                int fromIndex = IndexOfReference(container, analysis.FromNode);
                int toIndex = IndexOfReference(container, analysis.ToNode);
                if (fromIndex < 0 || toIndex < 0)
                {
                    throw new InvalidOperationException("源节点或目标节点不在预检确定的父容器中，无法应用连线重排。");
                }

                if (toIndex == fromIndex + 1)
                {
                    throw new InvalidOperationException("目标节点已紧随源节点之后，与预检结果不一致。");
                }

                container.RemoveAt(toIndex);
                int shiftedFromIndex = toIndex < fromIndex ? fromIndex - 1 : fromIndex;
                container.Insert(shiftedFromIndex + 1, analysis.ToNode);
                FlowNodeIdentity.Attach(flow);
            }
            catch (Exception ex)
            {
                RestoreOrder(container, snapshot);
                try
                {
                    FlowNodeIdentity.Attach(flow);
                }
                catch (Exception rollbackException)
                {
                    // 回滚后刷新快照失败不得遮蔽原始失败根因，仅附加诊断信息保留现场。
                    ex.Data["StudioLinkRollbackError"] = rollbackException;
                }

                throw new StudioLinkEditException(
                    StudioLinkErrorCodes.ApplyFailed,
                    "手动连线重排应用失败，已恢复原有节点顺序：" + ex.Message,
                    precheck,
                    ex);
            }

            return plan;
        }

        private static int IndexOfReference(List<ProjectNode> nodes, ProjectNode target)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (ReferenceEquals(nodes[i], target))
                {
                    return i;
                }
            }

            return -1;
        }

        private static void RestoreOrder(List<ProjectNode> container, List<ProjectNode> snapshot)
        {
            container.Clear();
            container.AddRange(snapshot);
        }
    }
}
