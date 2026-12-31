using System;
using System.Collections.Generic;

namespace Veyora.Flow
{
    /// <summary>
    /// 实例级节点处理器注册表：按稳定字符串工具标识索引，零静态状态，配置完成后可被并发执行器安全读取。
    /// </summary>
    public sealed class FlowNodeHandlerRegistry : IFlowNodeHandlerRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, IFlowNodeHandler> _handlers =
            new Dictionary<string, IFlowNodeHandler>(StringComparer.Ordinal);

        /// <summary>创建空注册表。</summary>
        public FlowNodeHandlerRegistry()
        {
        }

        /// <summary>使用给定处理器创建注册表并逐个注册。</summary>
        public FlowNodeHandlerRegistry(IEnumerable<IFlowNodeHandler> handlers)
        {
            if (handlers == null)
            {
                return;
            }

            foreach (IFlowNodeHandler handler in handlers)
            {
                Register(handler);
            }
        }

        /// <summary>
        /// 创建注册了全部 6 类内置处理器（Condition/Loop/Assign/DataCompute/Delay/BuildPp）的注册表。
        /// 上层平台与扩展模块可继续注册视觉/设备/自定义工具处理器。
        /// </summary>
        public static FlowNodeHandlerRegistry CreateBuiltIn()
        {
            var registry = new FlowNodeHandlerRegistry();
            registry.Register(new ConditionBlockNodeHandler());
            registry.Register(new LoopBlockNodeHandler());
            registry.Register(new AssignNodeHandler());
            registry.Register(new DataComputeNodeHandler());
            registry.Register(new DelayNodeHandler());
            registry.Register(new BuildPpNodeHandler());
            return registry;
        }

        /// <inheritdoc />
        public void Register(IFlowNodeHandler handler)
        {
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            if (!ToolTypeIds.IsValid(handler.ToolTypeId))
            {
                throw new ArgumentOutOfRangeException(nameof(handler), "处理器声明了无效的工具类型标识：" + (handler.ToolTypeId ?? "(空)"));
            }

            lock (_sync)
            {
                if (_handlers.ContainsKey(handler.ToolTypeId))
                {
                    throw new InvalidOperationException("工具类型 " + handler.ToolTypeId + " 已注册处理器。");
                }

                _handlers[handler.ToolTypeId] = handler;
            }
        }

        /// <inheritdoc />
        public bool TryGetHandler(string toolTypeId, out IFlowNodeHandler handler)
        {
            handler = null;
            if (string.IsNullOrEmpty(toolTypeId))
            {
                return false;
            }

            lock (_sync)
            {
                return _handlers.TryGetValue(toolTypeId, out handler);
            }
        }
    }
}
