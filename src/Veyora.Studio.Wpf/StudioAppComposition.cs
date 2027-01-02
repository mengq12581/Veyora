using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Core.Geometry;
using Veyora.Core.Roi;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.AffineTransform;
using Veyora.Studio.Wpf.Editors.Assign;
using Veyora.Studio.Wpf.Editors.BuildPp;
using Veyora.Studio.Wpf.Editors.CalibCoord;
using Veyora.Studio.Wpf.Editors.Camera;
using Veyora.Studio.Wpf.Editors.Condition;
using Veyora.Studio.Wpf.Editors.CreateRoi;
using Veyora.Studio.Wpf.Editors.DataCompute;
using Veyora.Studio.Wpf.Editors.Delay;
using Veyora.Studio.Wpf.Editors.Loop;
using Veyora.Studio.Wpf.Editors.LumaCheck;
using Veyora.Studio.Wpf.Editors.Matching;
using Veyora.Studio.Wpf.Editors.MeasureCalib;
using Veyora.Studio.Wpf.Editors.MeasureCircle;
using Veyora.Studio.Wpf.Editors.PositionCorrection;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.Wpf
{
    /// <summary>
    /// 可选的算子编辑器宿主服务委托集合：由组合根注入给 5 大核心算子工厂，
    /// 供文件/目录选择弹窗、模板训练与暂存、上游位姿捕获、显示配置重绘回调与画布双向同步使用。
    /// 未注入的委托保持 null，各算子编辑器各自优雅降级而不崩溃。
    /// </summary>
    public sealed class StudioOperatorEditorHostBindings
    {
        /// <summary>图像文件选择委托（参数为初始目录，取消返回 null）。</summary>
        public Func<string, string> PickImageFile { get; set; }

        /// <summary>文件夹选择委托（参数为初始目录，取消返回 null）。</summary>
        public Func<string, string> PickFolder { get; set; }

        /// <summary>模板匹配训练/保存服务（供三级模板草稿窗真实训练暂存模型）。</summary>
        public IMatchingService MatchingService { get; set; }

        /// <summary>模板训练预览帧提供委托（返回独立持有的帧，训练结束后由编辑器释放）。</summary>
        public Func<VisionFrameSnapshot> PreviewFrameProvider { get; set; }

        /// <summary>模板暂存资源根提供委托（其下 `.staging-models/` 存放隔离暂存模型）。</summary>
        public Func<string> StagingRootProvider { get; set; }

        /// <summary>暂存映射登记回调：(stagedFilePath, targetRelativeModelPath)。</summary>
        public Action<string, string> RegisterStagedModel { get; set; }

        /// <summary>模板匹配显示配置变更回调（仅触发画布重绘，绝不跑算子不写历史）。</summary>
        public Action<JObject> OnMatchingDisplayConfigChanged { get; set; }

        /// <summary>上游位姿捕获委托（供位置修正编辑器一键创建基准参考位姿）。</summary>
        public Func<CancellationToken, Task<ImagePosePx?>> CaptureUpstreamPoseAsync { get; set; }

        /// <summary>测圆显示配置变更回调（仅触发画布重绘，绝不跑算子不写历史）。</summary>
        public Action<MeasureCircleDisplayConfig> OnMeasureCircleDisplayConfigChanged { get; set; }

        /// <summary>测圆草稿圆卡尺几何变更回调（推送画布圆卡尺手柄）。</summary>
        public Action<CircleCaliperGeometryDto> OnMeasureCircleDraftCaliperChanged { get; set; }

        /// <summary>创建 ROI 草稿几何变更回调（推送画布 ROI 编辑几何）。</summary>
        public Action<RoiShape> OnCreateRoiDraftRoiChanged { get; set; }

        /// <summary>九点 / 坐标标定计算服务（供 CalibCoord 算子编辑器真实计算与验证标定）。</summary>
        public INinePointCalibrationService NinePointCalibrationService { get; set; }

        /// <summary>当前流程变量名列表提供委托（供 DataCompute / Assign 提供流程变量候选）。</summary>
        public Func<IReadOnlyList<string>> FlowVariableNamesProvider { get; set; }
    }

    /// <summary>
    /// Studio 组合根辅助：集中提供工具目录描述加载（来自通用平台工具注册表，不含任何 6418 域扩展）。
    /// App 启动与 STA 视觉测试共用同一装配来源，避免测试与运行时目录漂移。
    /// </summary>
    public static class StudioAppComposition
    {
        /// <summary>从通用平台工具注册表加载首期 15 个内置工具描述（不含 ScrewResult 等外部域扩展）。</summary>
        public static IReadOnlyList<VisionToolDescriptor> LoadPlatformToolDescriptors()
        {
            using (var modelCache = new HalconModelCache())
            {
                PlatformToolRegistry registry = PlatformToolRegistry.Create(null, modelCache, null);
                return registry.Descriptors;
            }
        }

        /// <summary>
        /// 创建组合根级算子编辑器工厂注册表装配入口：
        /// 统一注册全部 15 个内置通用工具算子工厂（5 大核心视觉算子 + 10 个通用几何/标定/流控数据算子），
        /// 未注册工厂的外部或未知工具仍由协调器优雅降级为只读兜底视图。
        /// 可选传入 <paramref name="bindings"/> 注入宿主服务委托；委托在每次编辑器交互时读取最新值，
        /// 允许宿主在创建视图模型后再回填绑定。
        /// </summary>
        public static OperatorEditorFactoryRegistry CreateOperatorEditorFactoryRegistry(StudioOperatorEditorHostBindings bindings = null)
        {
            var effective = bindings ?? new StudioOperatorEditorHostBindings();
            var registry = new OperatorEditorFactoryRegistry();

            registry.Register(new CameraOperatorEditorFactory(
                pickImageFile: initialDirectory =>
                {
                    Func<string, string> handler = effective.PickImageFile;
                    return handler != null ? handler(initialDirectory) : null;
                },
                pickFolder: initialDirectory =>
                {
                    Func<string, string> handler = effective.PickFolder;
                    return handler != null ? handler(initialDirectory) : null;
                }));

            registry.Register(new CreateRoiOperatorEditorFactory(
                onDraftRoiChanged: shape =>
                {
                    Action<RoiShape> handler = effective.OnCreateRoiDraftRoiChanged;
                    if (handler != null && shape != null)
                    {
                        handler(shape);
                    }
                }));

            registry.Register(new MatchingOperatorEditorFactory(
                matchingService: effective.MatchingService,
                previewFrameProvider: () =>
                {
                    Func<VisionFrameSnapshot> handler = effective.PreviewFrameProvider;
                    return handler != null ? handler() : null;
                },
                stagingRootProvider: () =>
                {
                    Func<string> handler = effective.StagingRootProvider;
                    return handler != null ? handler() : null;
                },
                subDraftApplier: null,
                registerStagedModel: (stagedFilePath, targetRelativeModelPath) =>
                {
                    Action<string, string> handler = effective.RegisterStagedModel;
                    if (handler != null)
                    {
                        handler(stagedFilePath, targetRelativeModelPath);
                    }
                },
                onDisplayConfigChanged: overlay =>
                {
                    Action<JObject> handler = effective.OnMatchingDisplayConfigChanged;
                    if (handler != null && overlay != null)
                    {
                        handler(overlay);
                    }
                }));

            registry.Register(new PositionCorrectionOperatorEditorFactory(
                captureUpstreamPoseAsync: cancellationToken =>
                {
                    Func<CancellationToken, Task<ImagePosePx?>> handler = effective.CaptureUpstreamPoseAsync;
                    return handler != null ? handler(cancellationToken) : Task.FromResult<ImagePosePx?>(null);
                }));

            registry.Register(new MeasureCircleOperatorEditorFactory(
                onDisplayConfigChanged: config =>
                {
                    Action<MeasureCircleDisplayConfig> handler = effective.OnMeasureCircleDisplayConfigChanged;
                    if (handler != null && config != null)
                    {
                        handler(config);
                    }
                },
                onDraftCaliperChanged: geometry =>
                {
                    Action<CircleCaliperGeometryDto> handler = effective.OnMeasureCircleDraftCaliperChanged;
                    if (handler != null && geometry != null)
                    {
                        handler(geometry);
                    }
                }));

            Func<IReadOnlyList<string>> flowVariableNamesProvider = () =>
            {
                Func<IReadOnlyList<string>> handler = effective.FlowVariableNamesProvider;
                return handler != null ? handler() : null;
            };

            registry.Register(new BuildPpOperatorEditorFactory());
            registry.Register(new LumaCheckOperatorEditorFactory());
            registry.Register(new AffineTransformOperatorEditorFactory());
            registry.Register(new MeasureCalibOperatorEditorFactory());
            registry.Register(new CalibCoordOperatorEditorFactory(effective.NinePointCalibrationService));
            registry.Register(new DataComputeOperatorEditorFactory(flowVariableNamesProvider));
            registry.Register(new DelayOperatorEditorFactory());
            registry.Register(new ConditionOperatorEditorFactory());
            registry.Register(new LoopOperatorEditorFactory());
            registry.Register(new AssignOperatorEditorFactory(flowVariableNamesProvider));

            return registry;
        }
    }
}
