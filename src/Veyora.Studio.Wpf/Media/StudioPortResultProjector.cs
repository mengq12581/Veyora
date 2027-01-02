using System;
using System.Collections.Generic;

using Veyora.Flow;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf.Media
{
    /// <summary>
    /// 节点输出端口结果投影器：把单轮运行媒体快照中的真实端口值投影为只读 <see cref="PortRowViewModel"/> 列表。
    /// 仅当节点本轮确实执行（<c>nodeWasExecuted == true</c>）、媒体快照存在且端口值命中时填入真实格式化值；
    /// 未运行 / 禁用 / 跳过 / 失败未产出的端口一律填入空态“—”，每次投影均新建行对象，绝不残留上一轮数值。
    /// </summary>
    public sealed class StudioPortResultProjector
    {
        /// <summary>无真实结果时的空态占位文本。</summary>
        public const string EmptyValueText = "—";

        /// <summary>
        /// 初始化无状态端口结果投影器。
        /// </summary>
        public StudioPortResultProjector()
        {
        }

        /// <summary>
        /// 投影指定节点的输出端口结果行。
        /// </summary>
        /// <param name="outputPorts">节点输出端口描述列表；为空时返回空列表。</param>
        /// <param name="nodeKey">节点运行时键（v3 为 NodeId，legacy 为 NodeName）。</param>
        /// <param name="nodeWasExecuted">该节点本轮是否真实执行（禁用/跳过/未运行/失败未产出均传 false）。</param>
        /// <param name="mediaSnapshot">本轮运行的媒体与端口值快照；为空时全部端口为空态“—”。</param>
        /// <returns>与输出端口顺序一致的只读端口行列表。</returns>
        public IReadOnlyList<PortRowViewModel> Project(
            IReadOnlyList<PortDescriptor> outputPorts,
            string nodeKey,
            bool nodeWasExecuted,
            StudioRunMediaSnapshot mediaSnapshot)
        {
            if (outputPorts == null || outputPorts.Count == 0)
            {
                return Array.Empty<PortRowViewModel>();
            }

            var rows = new List<PortRowViewModel>(outputPorts.Count);
            bool canReadSnapshot = nodeWasExecuted
                && mediaSnapshot != null
                && !string.IsNullOrWhiteSpace(nodeKey);

            for (int i = 0; i < outputPorts.Count; i++)
            {
                PortDescriptor port = outputPorts[i];
                if (port == null)
                {
                    continue;
                }

                string valueText = EmptyValueText;
                if (canReadSnapshot)
                {
                    string formatted;
                    if (mediaSnapshot.TryGetPortValue(nodeKey, port.Name, out formatted)
                        && !string.IsNullOrWhiteSpace(formatted))
                    {
                        valueText = formatted;
                    }
                }

                rows.Add(new PortRowViewModel(port, valueText));
            }

            return Array.AsReadOnly(rows.ToArray());
        }
    }
}
