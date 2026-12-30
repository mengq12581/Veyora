using System;
using System.Collections.Generic;

using HalconDotNet;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Station6418.Domain.Inspection;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站节点处理器装配依赖包；未指定服务时自动使用无状态默认实现，零静态全局状态。
    /// </summary>
    public sealed class StationFlowDependencies
    {
        public IHalconImageService ImageService { get; set; }

        public IMatchingService MatchingService { get; set; }

        public IPositionCorrectionService PositionCorrectionService { get; set; }

        public ICircleMeasurementService CircleMeasurementService { get; set; }

        public IRoiCreationService RoiCreationService { get; set; }

        public ILumaCheckService LumaCheckService { get; set; }

        public IMeasureCalibrationService MeasureCalibrationService { get; set; }

        public INinePointCalibrationService NinePointCalibrationService { get; set; }

        public IAffineTransformService AffineTransformService { get; set; }

        public IScrewJudgeService ScrewJudgeService { get; set; }

        public Func<string, CameraNodeParams, IFrameCameraDevice> CameraResolver { get; set; }

        /// <summary>可选帧快照创建工厂（为空时默认调用 VisionFrameSnapshot.CreateOwnedCopy）。</summary>
        public Func<HImage, string, IReadOnlyList<OverlayShapeDescriptor>, bool, OperationResult<VisionFrameSnapshot>> SnapshotFactory { get; set; }

        public int CaptureTimeoutMs { get; set; } = 5000;
    }

    /// <summary>
    /// 6418 工站流程注册表工厂：在 <see cref="FlowNodeHandlerRegistry.CreateBuiltIn"/> 基础上
    /// 注册全部 10 类视觉/设备/判定适配器，将 <c>Veyora.Halcon</c> 与 <c>Veyora.Devices</c> 装配入 <c>Veyora.Flow</c>。
    /// </summary>
    public static class StationFlowRegistry
    {
        /// <summary>
        /// 创建包含全部内置节点与 6418 工站视觉/设备节点的完整处理器注册表。
        /// </summary>
        /// <param name="modelCache">由调用方会话持有与释放的模板句柄缓存。</param>
        /// <param name="projectBaseDirectory">工程基准目录，用于解析相对模型与图像路径。</param>
        /// <param name="dependencies">可选服务替换项，为空时使用默认无状态实现。</param>
        public static FlowNodeHandlerRegistry Create(
            HalconModelCache modelCache,
            string projectBaseDirectory = null,
            StationFlowDependencies dependencies = null)
        {
            if (modelCache == null)
            {
                throw new ArgumentNullException(nameof(modelCache));
            }

            StationFlowDependencies deps = dependencies ?? new StationFlowDependencies();
            IHalconImageService imageService = deps.ImageService ?? new HalconImageService();
            IMatchingService matchingService = deps.MatchingService ?? new MatchingService();
            IPositionCorrectionService positionService = deps.PositionCorrectionService ?? new PositionCorrectionService();
            ICircleMeasurementService circleService = deps.CircleMeasurementService ?? new CircleMeasurementService();
            IRoiCreationService roiService = deps.RoiCreationService ?? new RoiCreationService();
            ILumaCheckService lumaService = deps.LumaCheckService ?? new LumaCheckService();
            IMeasureCalibrationService measureCalibService = deps.MeasureCalibrationService ?? new MeasureCalibrationService();
            INinePointCalibrationService ninePointService = deps.NinePointCalibrationService ?? new NinePointCalibrationService();
            IAffineTransformService affineService = deps.AffineTransformService ?? new AffineTransformService();
            IScrewJudgeService judgeService = deps.ScrewJudgeService ?? new ScrewJudgeService();

            FlowNodeHandlerRegistry registry = FlowNodeHandlerRegistry.CreateBuiltIn();
            registry.Register(new CameraNodeHandler(imageService, projectBaseDirectory, deps.CameraResolver, deps.CaptureTimeoutMs));
            registry.Register(new MatchingNodeHandler(matchingService, modelCache, projectBaseDirectory));
            registry.Register(new PositionCorrectionNodeHandler(positionService));
            registry.Register(new MeasureCircleNodeHandler(circleService));
            registry.Register(new CreateRoiNodeHandler(roiService));
            registry.Register(new LumaCheckNodeHandler(lumaService));
            registry.Register(new MeasureCalibNodeHandler(measureCalibService));
            registry.Register(new CalibCoordNodeHandler(ninePointService));
            registry.Register(new AffineTransformNodeHandler(affineService));
            registry.Register(new ScrewResultNodeHandler(judgeService, circleService));
            return registry;
        }
    }
}
