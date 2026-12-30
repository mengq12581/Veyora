using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Core;

namespace Veyora.Flow
{
    /// <summary>
    /// 流程树节点类型。
    /// </summary>
    public enum FlowNodeKind
    {
        Root = 0,
        Group = 1,
        Step = 2,
        Condition = 3
    }

    /// <summary>
    /// 流程节点的不可变描述信息。
    /// </summary>
    public sealed class FlowNodeDescriptor
    {
        /// <summary>
        /// 初始化流程节点描述。
        /// </summary>
        public FlowNodeDescriptor(string nodeId, string displayName, FlowNodeKind kind)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
            {
                throw new ArgumentException("节点标识不能为空。", nameof(nodeId));
            }

            NodeId = nodeId;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? nodeId : displayName;
            Kind = kind;
        }

        /// <summary>
        /// 节点唯一标识。
        /// </summary>
        public string NodeId { get; }

        /// <summary>
        /// 界面展示名称。
        /// </summary>
        public string DisplayName { get; }

        /// <summary>
        /// 节点类型。
        /// </summary>
        public FlowNodeKind Kind { get; }
    }

    /// <summary>
    /// 单次流程执行上下文，用于显式传递会话标识、批次与中间数据，避免依赖静态可变状态。
    /// </summary>
    public sealed class FlowExecutionContext
    {
        private readonly Dictionary<string, object> _items = new Dictionary<string, object>(StringComparer.Ordinal);

        /// <summary>
        /// 初始化执行上下文。
        /// </summary>
        public FlowExecutionContext(string sessionId, string recipeId)
        {
            SessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId;
            RecipeId = recipeId ?? string.Empty;
            StartedAtUtc = DateTimeOffset.UtcNow;
        }

        /// <summary>
        /// 本次执行会话唯一标识。
        /// </summary>
        public string SessionId { get; }

        /// <summary>
        /// 当前使用的配方标识。
        /// </summary>
        public string RecipeId { get; }

        /// <summary>
        /// 执行开始时间（UTC）。
        /// </summary>
        public DateTimeOffset StartedAtUtc { get; }

        /// <summary>
        /// 写入上下文键值数据。
        /// </summary>
        public void SetItem(string key, object value)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new ArgumentException("上下文键名不能为空。", nameof(key));
            }

            _items[key] = value;
        }

        /// <summary>
        /// 尝试按类型读取上下文数据。
        /// </summary>
        public bool TryGetItem<TValue>(string key, out TValue value)
        {
            if (key != null && _items.TryGetValue(key, out object raw) && raw is TValue typed)
            {
                value = typed;
                return true;
            }

            value = default(TValue);
            return false;
        }
    }

    /// <summary>
    /// 树形视觉流程节点契约。
    /// </summary>
    public interface IFlowNode
    {
        /// <summary>
        /// 节点描述信息。
        /// </summary>
        FlowNodeDescriptor Descriptor { get; }

        /// <summary>
        /// 子节点只读集合（叶子节点返回空集合）。
        /// </summary>
        IReadOnlyList<IFlowNode> Children { get; }

        /// <summary>
        /// 异步执行当前节点逻辑。
        /// </summary>
        Task<OperationResult> ExecuteAsync(FlowExecutionContext context, CancellationToken ct);
    }

    /// <summary>
    /// 流程运行会话契约，约束单次运行与停止生命周期。
    /// </summary>
    public interface IFlowSession : IDisposable
    {
        /// <summary>
        /// 会话唯一标识。
        /// </summary>
        string SessionId { get; }

        /// <summary>
        /// 指示当前会话是否正在执行流程。
        /// </summary>
        bool IsRunning { get; }

        /// <summary>
        /// 执行指定根节点流程。
        /// </summary>
        Task<OperationResult> RunOnceAsync(IFlowNode rootNode, FlowExecutionContext context, CancellationToken ct);
    }
}
