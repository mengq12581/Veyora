using System;
using System.Collections.Generic;

using Veyora.Flow;

namespace Veyora.Studio.Wpf.Editors.DataCompute
{
    /// <summary>
    /// 数据计算（<see cref="ToolTypeIds.DataCompute"/>）算子参数编辑器工厂：
    /// 支持注入可选的流程变量名提供者（<c>FlowVariableNamesProvider</c>），供输出变量下拉候选与快捷插入变量候选项使用。
    /// </summary>
    public sealed class DataComputeOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly Func<IReadOnlyList<string>> _flowVariableNamesProvider;

        /// <summary>初始化数据计算编辑器工厂。</summary>
        /// <param name="flowVariableNamesProvider">可选的当前流程变量名提供者；为 null 时输出变量候选为空。</param>
        public DataComputeOperatorEditorFactory(Func<IReadOnlyList<string>> flowVariableNamesProvider = null)
        {
            _flowVariableNamesProvider = flowVariableNamesProvider;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.DataCompute; }
        }

        /// <summary>
        /// 旧式纯参数工厂入口：按节点构造独立上下文并返回编辑器实例（编辑器仅操作传入节点副本）。
        /// </summary>
        public object CreateEditor(ProjectNode node)
        {
            if (node == null)
            {
                throw new ArgumentNullException(nameof(node));
            }

            var context = new OperatorEditorContext(
                string.Empty,
                FlowNodeIdentity.GetRuntimeKey(node),
                node.Name ?? string.Empty,
                ToolTypeIds.DataCompute,
                "数据计算",
                false,
                string.Empty,
                node,
                null,
                null,
                null);
            return CreateStudioEditor(context);
        }

        /// <inheritdoc />
        public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            return new DataComputeOperatorEditorViewModel(context, _flowVariableNamesProvider);
        }
    }
}
