using System;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站节点装配依赖包：继承通用平台依赖并增加 6418 锁付判定服务，零静态全局状态。
    /// </summary>
    public sealed class StationFlowDependencies : PlatformFlowDependencies
    {
        public IScrewJudgeService ScrewJudgeService { get; set; }
    }

    /// <summary>
    /// 6418 工站流程注册表门面：委托通用平台注册全部内置与通用视觉工具，
    /// 再由 6418 领域扩展包 <see cref="Station6418ToolPackage"/> 注册专属判定工具，保持外部调用零破坏。
    /// </summary>
    public static class StationFlowRegistry
    {
        /// <summary>
        /// 创建包含已登记工具描述、参数绑定、通用视觉处理器与 6418 扩展工具的平台注册表。
        /// </summary>
        public static PlatformToolRegistry CreateToolRegistry(
            HalconModelCache modelCache,
            string projectBaseDirectory = null,
            StationFlowDependencies dependencies = null)
        {
            if (modelCache == null)
            {
                throw new ArgumentNullException(nameof(modelCache));
            }

            StationFlowDependencies deps = dependencies ?? new StationFlowDependencies();
            PlatformToolRegistry platform = PlatformToolRegistry.Create(deps, modelCache, projectBaseDirectory);
            // 复用平台已解析的测圆服务实例，保持与基线一致的测圆/判定单实例共享语义。
            Station6418ToolPackage.Register(platform, deps.ScrewJudgeService, platform.CircleMeasurementService);
            return platform;
        }

        /// <summary>
        /// 创建包含全部内置节点、通用视觉/设备节点与 6418 锁付判定节点的完整处理器注册表。
        /// </summary>
        /// <param name="modelCache">由调用方会话持有与释放的模板句柄缓存。</param>
        /// <param name="projectBaseDirectory">工程基准目录，用于解析相对模型与图像路径。</param>
        /// <param name="dependencies">可选服务替换项，为空时使用默认无状态实现。</param>
        public static FlowNodeHandlerRegistry Create(
            HalconModelCache modelCache,
            string projectBaseDirectory = null,
            StationFlowDependencies dependencies = null)
        {
            return CreateToolRegistry(modelCache, projectBaseDirectory, dependencies).Handlers;
        }
    }
}
