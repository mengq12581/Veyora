using System;
using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 领域工具扩展模块：实现统一 <see cref="IVisionToolModule"/> 契约，向平台注册
    /// ScrewResult 判定工具的描述、处理器与参数绑定，使通用内核与平台装配层零 6418 耦合。
    /// </summary>
    public sealed class Station6418ToolPackage : IVisionToolModule
    {
        private const string PackageModuleId = "station6418";

        private readonly IScrewJudgeService _judgeService;
        private readonly ICircleMeasurementService _circleService;

        /// <summary>
        /// 初始化 6418 领域扩展模块；未指定服务时使用默认无状态实现。
        /// </summary>
        public Station6418ToolPackage(
            IScrewJudgeService judgeService = null,
            ICircleMeasurementService circleService = null)
        {
            _judgeService = judgeService ?? new ScrewJudgeService();
            _circleService = circleService ?? new CircleMeasurementService();
        }

        /// <summary>模块唯一标识。</summary>
        public string ModuleId
        {
            get { return PackageModuleId; }
        }

        /// <summary>模块提供的工具描述。</summary>
        public IEnumerable<VisionToolDescriptor> Tools
        {
            get
            {
                yield return CreateDescriptor();
            }
        }

        /// <summary>模块提供的执行处理器。</summary>
        public IEnumerable<IFlowNodeHandler> Handlers
        {
            get
            {
                yield return new ScrewResultNodeHandler(_judgeService, _circleService);
            }
        }

        /// <summary>模块提供的参数绑定器。</summary>
        public IEnumerable<IToolParameterBinder> ParameterBinders
        {
            get
            {
                yield return new ScrewResultParameterBinder();
            }
        }

        /// <summary>6418 判定工具当前不注册参数编辑器工厂（参数由工站配置提供）。</summary>
        public IEnumerable<IOperatorEditorFactory> EditorFactories
        {
            get { yield break; }
        }

        /// <summary>注册 6418 专属参数绑定器（供仅需参数绑定的调用方复用）。</summary>
        public static void RegisterParameterBinders(ToolParameterBinderRegistry registry)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            var package = new Station6418ToolPackage();
            foreach (IToolParameterBinder binder in package.ParameterBinders)
            {
                registry.Register(binder);
            }
        }

        /// <summary>
        /// 通过统一模块注册入口向平台挂载 6418 锁付判定工具；未指定服务时使用默认无状态实现。
        /// </summary>
        public static void Register(
            PlatformToolRegistry registry,
            IScrewJudgeService judgeService = null,
            ICircleMeasurementService circleService = null)
        {
            if (registry == null)
            {
                throw new ArgumentNullException(nameof(registry));
            }

            registry.RegisterModule(new Station6418ToolPackage(judgeService, circleService));
        }

        private static VisionToolDescriptor CreateDescriptor()
        {
            return new VisionToolDescriptor(
                Station6418ToolIds.ScrewResult,
                "6418 领域",
                "锁付判定",
                new[] { "ScrewResult", "锁付判定", "螺钉判定" },
                null,
                new[]
                {
                    new PortDescriptor(StationFlowPorts.Before, "锁前状态", ToolPortValueKind.Text),
                    new PortDescriptor(StationFlowPorts.After, "锁后状态", ToolPortValueKind.Text),
                    new PortDescriptor(StationFlowPorts.Detail, "判定详情", ToolPortValueKind.Text),
                    new PortDescriptor(StationFlowPorts.Pass, "通过", ToolPortValueKind.Boolean),
                    new PortDescriptor(StationFlowPorts.HoleDistance, "锁前偏距", ToolPortValueKind.Number),
                    new PortDescriptor(StationFlowPorts.HeadDistance, "锁后偏距", ToolPortValueKind.Number),
                    new PortDescriptor(PlatformFlowPorts.Mean, "亮度均值", ToolPortValueKind.Number),
                    new PortDescriptor(PlatformFlowPorts.Max, "亮度最大", ToolPortValueKind.Number),
                    new PortDescriptor(PlatformFlowPorts.ValidArea, "有效面积", ToolPortValueKind.Number),
                    new PortDescriptor(StationFlowPorts.HoleResult, "孔检测结果", ToolPortValueKind.Any)
                },
                () => new JObject());
        }

        /// <summary>6418 判定节点参数由工站配置提供，绑定沿用既有语义。</summary>
        private sealed class ScrewResultParameterBinder : IToolParameterBinder
        {
            public string ToolTypeId
            {
                get { return Station6418ToolIds.ScrewResult; }
            }

            public OperationResult Bind(ProjectNode node, FlowRunOverrides overrides)
            {
                return OperationResult.Ok("螺钉判定参数由工站配置提供。");
            }
        }
    }
}
