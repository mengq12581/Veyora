using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using HalconDotNet;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Overlay;
using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform.FlowAdapters;

namespace Veyora.Platform
{
    /// <summary>
    /// 平台通用工具装配依赖：仅包含视觉/相机通用服务，不含任何工站领域判定服务。
    /// </summary>
    public class PlatformFlowDependencies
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

        public Func<string, CameraNodeParams, IFrameCameraDevice> CameraResolver { get; set; }

        /// <summary>可选帧快照创建工厂（为空时默认调用 VisionFrameSnapshot.CreateOwnedCopy）。</summary>
        public Func<HImage, string, IReadOnlyList<OverlayShapeDescriptor>, bool, OperationResult<VisionFrameSnapshot>> SnapshotFactory { get; set; }

        public int CaptureTimeoutMs { get; set; } = 5000;
    }

    /// <summary>
    /// 通用视觉平台工具注册表：聚合执行处理器、参数绑定、工具描述目录与参数编辑器工厂。
    /// 实例级、零静态可变状态；工站专用工具通过扩展模块挂载，平台本身不感知任何工站域类型。
    /// </summary>
    public sealed class PlatformToolRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, VisionToolDescriptor> _descriptors =
            new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
        private readonly List<VisionToolDescriptor> _orderedDescriptors = new List<VisionToolDescriptor>();

        private PlatformToolRegistry(
            FlowNodeHandlerRegistry handlers,
            ToolParameterBinderRegistry parameterBinders,
            ICircleMeasurementService circleMeasurementService)
        {
            Handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
            ParameterBinders = parameterBinders ?? throw new ArgumentNullException(nameof(parameterBinders));
            CircleMeasurementService = circleMeasurementService ?? throw new ArgumentNullException(nameof(circleMeasurementService));
            EditorFactories = new OperatorEditorFactoryRegistry();
        }

        /// <summary>节点执行处理器注册表。</summary>
        public FlowNodeHandlerRegistry Handlers { get; }

        /// <summary>平台创建时解析的测圆服务实例；测圆处理器与测圆相关扩展包共享同一实例。</summary>
        public ICircleMeasurementService CircleMeasurementService { get; }

        /// <summary>工具参数绑定注册表。</summary>
        public ToolParameterBinderRegistry ParameterBinders { get; }

        /// <summary>参数编辑器工厂注册表（纯接口，不携带界面类型）。</summary>
        public OperatorEditorFactoryRegistry EditorFactories { get; }

        /// <summary>按注册顺序返回工具描述快照。</summary>
        public IReadOnlyList<VisionToolDescriptor> Descriptors
        {
            get
            {
                lock (_sync)
                {
                    return new ReadOnlyCollection<VisionToolDescriptor>(_orderedDescriptors.ToList());
                }
            }
        }

        /// <summary>
        /// 创建内置通用平台注册表：6 个流程内置处理器 + 9 个通用视觉处理器与 15 个工具描述/参数绑定。
        /// </summary>
        public static PlatformToolRegistry Create(
            PlatformFlowDependencies dependencies = null,
            HalconModelCache modelCache = null,
            string projectBaseDirectory = null)
        {
            if (modelCache == null)
            {
                throw new ArgumentNullException(nameof(modelCache));
            }

            PlatformFlowDependencies deps = dependencies ?? new PlatformFlowDependencies();
            IHalconImageService imageService = deps.ImageService ?? new HalconImageService();
            IMatchingService matchingService = deps.MatchingService ?? new MatchingService();
            IPositionCorrectionService positionService = deps.PositionCorrectionService ?? new PositionCorrectionService();
            ICircleMeasurementService circleService = deps.CircleMeasurementService ?? new CircleMeasurementService();
            IRoiCreationService roiService = deps.RoiCreationService ?? new RoiCreationService();
            ILumaCheckService lumaService = deps.LumaCheckService ?? new LumaCheckService();
            IMeasureCalibrationService measureCalibService = deps.MeasureCalibrationService ?? new MeasureCalibrationService();
            INinePointCalibrationService ninePointService = deps.NinePointCalibrationService ?? new NinePointCalibrationService();
            IAffineTransformService affineService = deps.AffineTransformService ?? new AffineTransformService();

            var registry = new PlatformToolRegistry(FlowNodeHandlerRegistry.CreateBuiltIn(), ToolParameterBinderRegistry.CreateBuiltIn(), circleService);
            foreach (VisionToolDescriptor descriptor in BuiltInToolCatalog.CreateDescriptors())
            {
                registry.RegisterTool(descriptor);
            }

            registry.RegisterHandler(new CameraNodeHandler(imageService, projectBaseDirectory, deps.CameraResolver, deps.CaptureTimeoutMs));
            registry.RegisterHandler(new MatchingNodeHandler(matchingService, modelCache, projectBaseDirectory));
            registry.RegisterHandler(new PositionCorrectionNodeHandler(positionService));
            registry.RegisterHandler(new MeasureCircleNodeHandler(circleService));
            registry.RegisterHandler(new CreateRoiNodeHandler(roiService));
            registry.RegisterHandler(new LumaCheckNodeHandler(lumaService));
            registry.RegisterHandler(new MeasureCalibNodeHandler(measureCalibService));
            registry.RegisterHandler(new CalibCoordNodeHandler(ninePointService));
            registry.RegisterHandler(new AffineTransformNodeHandler(affineService));
            return registry;
        }

        /// <summary>
        /// 注册单个工具：描述必填，处理器/参数绑定/编辑器工厂按需提供；
        /// 先完成全部标识归属与重复校验再统一写入，任何冲突都不会留下部分注册状态。
        /// </summary>
        public void RegisterTool(
            VisionToolDescriptor descriptor,
            IFlowNodeHandler handler = null,
            IToolParameterBinder binder = null,
            IOperatorEditorFactory editorFactory = null)
        {
            if (descriptor == null)
            {
                throw new ArgumentNullException(nameof(descriptor));
            }

            ValidateToolOwnership(handler, descriptor.ToolTypeId, "处理器");
            ValidateToolOwnership(binder, descriptor.ToolTypeId, "参数绑定器");
            ValidateToolOwnership(editorFactory, descriptor.ToolTypeId, "编辑器工厂");

            lock (_sync)
            {
                if (_descriptors.ContainsKey(descriptor.ToolTypeId))
                {
                    throw new InvalidOperationException("工具类型 " + descriptor.ToolTypeId + " 已注册描述。");
                }

                ValidateNoExistingRegistration(descriptor.ToolTypeId, handler, binder, editorFactory);
                _descriptors.Add(descriptor.ToolTypeId, descriptor);
                _orderedDescriptors.Add(descriptor);
            }

            if (handler != null)
            {
                Handlers.Register(handler);
            }

            if (binder != null)
            {
                ParameterBinders.Register(binder);
            }

            if (editorFactory != null)
            {
                EditorFactories.Register(editorFactory);
            }
        }

        /// <summary>注册执行处理器；其工具标识必须已通过内置目录或扩展模块登记描述。</summary>
        public void RegisterHandler(IFlowNodeHandler handler)
        {
            if (handler == null)
            {
                throw new ArgumentNullException(nameof(handler));
            }

            if (!TryGetDescriptor(handler.ToolTypeId, out _))
            {
                throw new InvalidOperationException("工具类型 " + handler.ToolTypeId + " 尚未注册描述，不能注册处理器。");
            }

            Handlers.Register(handler);
        }

        /// <summary>
        /// 注册外部工具模块：先对描述、处理器、参数绑定与编辑器工厂完成全量预校验（空项、标识合法、
        /// 模块内无重复、与既有注册表无冲突、均具备已登记描述），全部通过后一次性提交；
        /// 任何校验失败均不写入注册表，避免残留半注册状态。
        /// </summary>
        public void RegisterModule(IVisionToolModule module)
        {
            if (module == null)
            {
                throw new ArgumentNullException(nameof(module));
            }

            if (string.IsNullOrWhiteSpace(module.ModuleId))
            {
                throw new ArgumentException("工具模块标识不能为空。", nameof(module));
            }

            List<VisionToolDescriptor> tools = (module.Tools ?? Enumerable.Empty<VisionToolDescriptor>()).ToList();
            List<IFlowNodeHandler> handlers = (module.Handlers ?? Enumerable.Empty<IFlowNodeHandler>()).ToList();
            List<IToolParameterBinder> binders = (module.ParameterBinders ?? Enumerable.Empty<IToolParameterBinder>()).ToList();
            List<IOperatorEditorFactory> editorFactories = (module.EditorFactories ?? Enumerable.Empty<IOperatorEditorFactory>()).ToList();

            var moduleToolIds = new HashSet<string>(StringComparer.Ordinal);
            lock (_sync)
            {
                foreach (VisionToolDescriptor descriptor in tools)
                {
                    if (descriptor == null)
                    {
                        throw new ArgumentException("工具模块 " + module.ModuleId + " 的描述不得为空。", nameof(module));
                    }

                    if (!moduleToolIds.Add(descriptor.ToolTypeId))
                    {
                        throw new InvalidOperationException("工具模块 " + module.ModuleId + " 包含重复工具标识 " + descriptor.ToolTypeId + "。");
                    }

                    if (_descriptors.ContainsKey(descriptor.ToolTypeId))
                    {
                        throw new InvalidOperationException("工具类型 " + descriptor.ToolTypeId + " 已注册描述。");
                    }
                }

                var moduleHandlerIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (IFlowNodeHandler handler in handlers)
                {
                    if (handler == null)
                    {
                        throw new ArgumentException("工具模块 " + module.ModuleId + " 的处理器不得为空。", nameof(module));
                    }

                    EnsureDescriptorAvailable(handler.ToolTypeId, moduleToolIds, "处理器");
                    if (!moduleHandlerIds.Add(handler.ToolTypeId) || Handlers.TryGetHandler(handler.ToolTypeId, out _))
                    {
                        throw new InvalidOperationException("工具类型 " + handler.ToolTypeId + " 已注册处理器。");
                    }
                }

                var moduleBinderIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (IToolParameterBinder binder in binders)
                {
                    if (binder == null)
                    {
                        throw new ArgumentException("工具模块 " + module.ModuleId + " 的参数绑定器不得为空。", nameof(module));
                    }

                    EnsureDescriptorAvailable(binder.ToolTypeId, moduleToolIds, "参数绑定器");
                    if (!moduleBinderIds.Add(binder.ToolTypeId) || ParameterBinders.TryGetBinder(binder.ToolTypeId, out _))
                    {
                        throw new InvalidOperationException("工具类型 " + binder.ToolTypeId + " 已注册参数绑定器。");
                    }
                }

                var moduleEditorIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (IOperatorEditorFactory editorFactory in editorFactories)
                {
                    if (editorFactory == null)
                    {
                        throw new ArgumentException("工具模块 " + module.ModuleId + " 的编辑器工厂不得为空。", nameof(module));
                    }

                    EnsureDescriptorAvailable(editorFactory.ToolTypeId, moduleToolIds, "编辑器工厂");
                    if (!moduleEditorIds.Add(editorFactory.ToolTypeId) || EditorFactories.TryGetFactory(editorFactory.ToolTypeId, out _))
                    {
                        throw new InvalidOperationException("工具类型 " + editorFactory.ToolTypeId + " 已注册编辑器工厂。");
                    }
                }

                foreach (VisionToolDescriptor descriptor in tools)
                {
                    _descriptors.Add(descriptor.ToolTypeId, descriptor);
                    _orderedDescriptors.Add(descriptor);
                }
            }

            foreach (IFlowNodeHandler handler in handlers)
            {
                Handlers.Register(handler);
            }

            foreach (IToolParameterBinder binder in binders)
            {
                ParameterBinders.Register(binder);
            }

            foreach (IOperatorEditorFactory editorFactory in editorFactories)
            {
                EditorFactories.Register(editorFactory);
            }
        }

        /// <summary>按工具标识查找描述。</summary>
        public bool TryGetDescriptor(string toolTypeId, out VisionToolDescriptor descriptor)
        {
            descriptor = null;
            if (string.IsNullOrEmpty(toolTypeId))
            {
                return false;
            }

            lock (_sync)
            {
                return _descriptors.TryGetValue(toolTypeId, out descriptor);
            }
        }

        /// <summary>按工具标识查找执行处理器。</summary>
        public bool TryGetHandler(string toolTypeId, out IFlowNodeHandler handler)
        {
            return Handlers.TryGetHandler(toolTypeId, out handler);
        }

        /// <summary>按工具标识查找参数绑定器。</summary>
        public bool TryGetParameterBinder(string toolTypeId, out IToolParameterBinder binder)
        {
            return ParameterBinders.TryGetBinder(toolTypeId, out binder);
        }

        /// <summary>按工具标识查找参数编辑器工厂。</summary>
        public bool TryGetEditorFactory(string toolTypeId, out IOperatorEditorFactory factory)
        {
            return EditorFactories.TryGetFactory(toolTypeId, out factory);
        }

        private void ValidateNoExistingRegistration(
            string toolTypeId,
            IFlowNodeHandler handler,
            IToolParameterBinder binder,
            IOperatorEditorFactory editorFactory)
        {
            if (handler != null && Handlers.TryGetHandler(toolTypeId, out _))
            {
                throw new InvalidOperationException("工具类型 " + toolTypeId + " 已注册处理器。");
            }

            if (binder != null && ParameterBinders.TryGetBinder(toolTypeId, out _))
            {
                throw new InvalidOperationException("工具类型 " + toolTypeId + " 已注册参数绑定器。");
            }

            if (editorFactory != null && EditorFactories.TryGetFactory(toolTypeId, out _))
            {
                throw new InvalidOperationException("工具类型 " + toolTypeId + " 已注册编辑器工厂。");
            }
        }

        private void EnsureDescriptorAvailable(string toolTypeId, HashSet<string> moduleToolIds, string role)
        {
            if (!ToolTypeIds.IsValid(toolTypeId))
            {
                throw new ArgumentOutOfRangeException(nameof(toolTypeId), role + "声明了无效的工具类型标识：" + (toolTypeId ?? "(空)"));
            }

            if (!moduleToolIds.Contains(toolTypeId) && !_descriptors.ContainsKey(toolTypeId))
            {
                throw new InvalidOperationException("工具类型 " + toolTypeId + " 尚未注册描述，不能注册" + role + "。");
            }
        }

        private static void ValidateToolOwnership(object item, string expectedToolTypeId, string role)
        {
            if (item == null)
            {
                return;
            }

            string actualToolTypeId;
            IFlowNodeHandler handler = item as IFlowNodeHandler;
            IToolParameterBinder binder = item as IToolParameterBinder;
            IOperatorEditorFactory editorFactory = item as IOperatorEditorFactory;
            if (handler != null)
            {
                actualToolTypeId = handler.ToolTypeId;
            }
            else if (binder != null)
            {
                actualToolTypeId = binder.ToolTypeId;
            }
            else if (editorFactory != null)
            {
                actualToolTypeId = editorFactory.ToolTypeId;
            }
            else
            {
                throw new ArgumentException("不支持的" + role + "类型。", nameof(item));
            }

            if (!string.Equals(actualToolTypeId, expectedToolTypeId, StringComparison.Ordinal))
            {
                throw new ArgumentException(role + "声明的工具类型 " + actualToolTypeId + " 与描述 " + expectedToolTypeId + " 不一致。", nameof(item));
            }
        }
    }

    /// <summary>
    /// 内置通用工具目录：15 个工具的描述、默认参数模板与端口元数据（纯数据，无界面依赖）。
    /// </summary>
    internal static class BuiltInToolCatalog
    {
        internal static IEnumerable<VisionToolDescriptor> CreateDescriptors()
        {
            yield return new VisionToolDescriptor(
                ToolTypeIds.Camera, "采集", "图像采集",
                new[] { "相机", "采图", "Camera" },
                null,
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "图像"),
                    Port("FrameInfo", "帧信息", ToolPortValueKind.Any, groupName: "图像"),
                    Port("SourcePath", "来源路径", ToolPortValueKind.Text, groupName: "图像"),
                    Port("Width", "宽", ToolPortValueKind.Integer, "px", "图像"),
                    Port("Height", "高", ToolPortValueKind.Integer, "px", "图像")
                },
                () => JObjectFactory.Camera());

            yield return new VisionToolDescriptor(
                ToolTypeIds.Matching, "定位", "模板匹配",
                new[] { "匹配", "matching", "定位" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入")
                },
                new[]
                {
                    Port("Coord", "位姿", ToolPortValueKind.Pose, groupName: "位姿"),
                    Port("X", "X", ToolPortValueKind.Number, "px", "位姿"),
                    Port("Y", "Y", ToolPortValueKind.Number, "px", "位姿"),
                    Port("Phi", "角度", ToolPortValueKind.Number, "rad", "位姿"),
                    Port("Score", "分数", ToolPortValueKind.Number, groupName: "匹配"),
                    Port("Scale", "缩放", ToolPortValueKind.Number, groupName: "匹配"),
                    Port("Overlays", "叠加层", ToolPortValueKind.Any, groupName: "叠加")
                },
                () => JObjectFactory.Matching());

            yield return new VisionToolDescriptor(
                ToolTypeIds.PositionCorrection, "定位", "位置修正",
                new[] { "位置纠正", "PositionCorrection", "补偿" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入"),
                    Port("Coord", "位姿", ToolPortValueKind.Pose, groupName: "输入")
                },
                new[]
                {
                    Port("Image", "修正图像", ToolPortValueKind.Image, groupName: "图像", isConditional: true),
                    Port("Coord", "当前位姿", ToolPortValueKind.Pose, groupName: "位姿"),
                    Port("X", "当前 X", ToolPortValueKind.Number, "px", "位姿"),
                    Port("Y", "当前 Y", ToolPortValueKind.Number, "px", "位姿"),
                    Port("Phi", "当前角度", ToolPortValueKind.Number, "rad", "位姿"),
                    Port("OffsetX", "X 偏移", ToolPortValueKind.Number, "px", "偏移"),
                    Port("OffsetY", "Y 偏移", ToolPortValueKind.Number, "px", "偏移"),
                    Port("OffsetPhi", "角度偏移", ToolPortValueKind.Number, "deg", "偏移"),
                    Port("HomMat2D", "变换矩阵", ToolPortValueKind.AffineMatrix, groupName: "矩阵"),
                    Port("CorrectionMat2D", "修正矩阵", ToolPortValueKind.AffineMatrix, groupName: "矩阵"),
                    Port("Result", "执行结果", ToolPortValueKind.Boolean, groupName: "结果")
                },
                () => JObjectFactory.PositionCorrection());

            yield return new VisionToolDescriptor(
                ToolTypeIds.MeasureCircle, "测量", "测圆",
                new[] { "圆心测量", "卡尺圆", "MeasureCircle" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入")
                },
                new[]
                {
                    Port("CenterX", "圆心 X", ToolPortValueKind.Number, "px", "圆心"),
                    Port("CenterY", "圆心 Y", ToolPortValueKind.Number, "px", "圆心"),
                    Port("Radius", "半径", ToolPortValueKind.Number, "px", "圆心"),
                    Port("Circle", "圆", ToolPortValueKind.Circle, groupName: "结果"),
                    Port("IsNoFit", "未拟合", ToolPortValueKind.Boolean, groupName: "结果"),
                    Port("EdgePointCount", "边缘点数", ToolPortValueKind.Integer, groupName: "结果"),
                    Port("Overlays", "叠加层", ToolPortValueKind.Any, groupName: "叠加")
                },
                () => JObjectFactory.MeasureCircle());

            yield return new VisionToolDescriptor(
                ToolTypeIds.BuildPp, "数据", "点点构建",
                new[] { "间距", "BuildPp" },
                new[]
                {
                    Port("X1", "点 1 X", ToolPortValueKind.Number, "px", "坐标"),
                    Port("Y1", "点 1 Y", ToolPortValueKind.Number, "px", "坐标"),
                    Port("X2", "点 2 X", ToolPortValueKind.Number, "px", "坐标"),
                    Port("Y2", "点 2 Y", ToolPortValueKind.Number, "px", "坐标")
                },
                new[]
                {
                    Port("MidX", "中点 X", ToolPortValueKind.Number, "px", "坐标"),
                    Port("MidY", "中点 Y", ToolPortValueKind.Number, "px", "坐标"),
                    Port("DeltaX", "X 差", ToolPortValueKind.Number, "px", "坐标"),
                    Port("DeltaY", "Y 差", ToolPortValueKind.Number, "px", "坐标"),
                    Port("Distance", "距离", ToolPortValueKind.Number, "px", "距离"),
                    Port("AngleRad", "角度（弧度）", ToolPortValueKind.Number, "rad", "角度"),
                    Port("AngleDeg", "角度（度）", ToolPortValueKind.Number, "deg", "角度"),
                    Port("Dis", "距离（旧别名）", ToolPortValueKind.Number, "px", "距离")
                },
                () => JObjectFactory.BuildPp());

            yield return new VisionToolDescriptor(
                ToolTypeIds.CreateROI, "区域", "创建区域",
                new[] { "ROI", "裁剪", "CreateROI" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入"),
                    Port("CentreX", "中心 X", ToolPortValueKind.Number, "px", "中心"),
                    Port("CentreY", "中心 Y", ToolPortValueKind.Number, "px", "中心")
                },
                new[]
                {
                    Port("ROI", "区域图像", ToolPortValueKind.Image, groupName: "图像"),
                    Port("RoiShape", "区域形状", ToolPortValueKind.Region, groupName: "区域"),
                    Port("Width", "宽", ToolPortValueKind.Integer, "px", "尺寸"),
                    Port("Height", "高", ToolPortValueKind.Integer, "px", "尺寸")
                },
                () => JObjectFactory.CreateRoi());

            yield return new VisionToolDescriptor(
                ToolTypeIds.LumaCheck, "测量", "亮度检查",
                new[] { "灰度", "LumaCheck", "亮度" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入"),
                    Port("Roi", "区域图像", ToolPortValueKind.Image, groupName: "输入")
                },
                new[]
                {
                    Port("Mean", "均值", ToolPortValueKind.Number, groupName: "灰度"),
                    Port("Max", "最大", ToolPortValueKind.Number, groupName: "灰度"),
                    Port("Min", "最小", ToolPortValueKind.Number, groupName: "灰度"),
                    Port("ValidArea", "有效面积", ToolPortValueKind.Number, "px", "面积"),
                    Port("Area", "面积", ToolPortValueKind.Number, "px", "面积"),
                    Port("GrayRange", "灰度范围", ToolPortValueKind.Number, groupName: "灰度")
                },
                () => JObjectFactory.LumaCheck());

            yield return new VisionToolDescriptor(
                ToolTypeIds.MeasureCalib, "标定", "测量标定",
                new[] { "比例标定", "MeasureCalib" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入")
                },
                new[]
                {
                    Port("ScaleX", "X 比例", ToolPortValueKind.Number, "mm/px", "标定"),
                    Port("ScaleY", "Y 比例", ToolPortValueKind.Number, "mm/px", "标定"),
                    Port("Rms", "RMS", ToolPortValueKind.Number, "px", "标定"),
                    Port("ValidDotCount", "有效点数", ToolPortValueKind.Integer, groupName: "标定"),
                    Port("BoardPoints", "标定点", ToolPortValueKind.Any, groupName: "标定")
                },
                () => JObjectFactory.MeasureCalib());

            yield return new VisionToolDescriptor(
                ToolTypeIds.CalibCoord, "标定", "九点标定",
                new[] { "NPointCal", "坐标标定", "CalibCoord" },
                new[]
                {
                    Port("InputX", "输入像素 X", ToolPortValueKind.Number, "px", "输入"),
                    Port("InputY", "输入像素 Y", ToolPortValueKind.Number, "px", "输入")
                },
                new[]
                {
                    Port("PixelToRobotMat", "像素到机械矩阵", ToolPortValueKind.AffineMatrix, groupName: "标定"),
                    Port("Rms", "RMS", ToolPortValueKind.Number, "px", "标定"),
                    Port("ScaleX", "X 比例", ToolPortValueKind.Number, "mm/px", "标定"),
                    Port("ScaleY", "Y 比例", ToolPortValueKind.Number, "mm/px", "标定"),
                    Port("RotationDeg", "旋转角", ToolPortValueKind.Number, "deg", "角度"),
                    Port("TiltDeg", "倾角", ToolPortValueKind.Number, "deg", "角度"),
                    Port("RotationMat", "旋转矩阵", ToolPortValueKind.AffineMatrix, groupName: "标定"),
                    Port("RotationCenterX", "旋转中心 X", ToolPortValueKind.Number, "mm", "旋转中心"),
                    Port("RotationCenterY", "旋转中心 Y", ToolPortValueKind.Number, "mm", "旋转中心")
                },
                () => JObjectFactory.CalibCoord());

            yield return new VisionToolDescriptor(
                ToolTypeIds.AffineTransform, "标定", "仿射变换",
                new[] { "Affine", "坐标变换", "AffineTransform" },
                new[]
                {
                    Port("Image", "图像", ToolPortValueKind.Image, groupName: "输入"),
                    Port("FromX", "源 X", ToolPortValueKind.Number, "px", "源位姿"),
                    Port("FromY", "源 Y", ToolPortValueKind.Number, "px", "源位姿"),
                    Port("FromR", "源角度", ToolPortValueKind.Number, "rad", "源位姿"),
                    Port("ToX", "目标 X", ToolPortValueKind.Number, "px", "目标位姿"),
                    Port("ToY", "目标 Y", ToolPortValueKind.Number, "px", "目标位姿"),
                    Port("ToR", "目标角度", ToolPortValueKind.Number, "rad", "目标位姿"),
                    Port("MapPointX", "待变换点 X", ToolPortValueKind.Number, "px", "点"),
                    Port("MapPointY", "待变换点 Y", ToolPortValueKind.Number, "px", "点")
                },
                new[]
                {
                    Port("Matrix", "矩阵", ToolPortValueKind.AffineMatrix, groupName: "矩阵"),
                    Port("HomMat2D", "齐次矩阵", ToolPortValueKind.AffineMatrix, groupName: "矩阵"),
                    Port("OutX", "输出 X", ToolPortValueKind.Number, "px", "变换结果", isConditional: true),
                    Port("OutY", "输出 Y", ToolPortValueKind.Number, "px", "变换结果", isConditional: true)
                },
                () => JObjectFactory.AffineTransform());

            yield return new VisionToolDescriptor(
                ToolTypeIds.Condition, "控制", "条件",
                new[] { "如果", "IF", "Condition" },
                new[]
                {
                    Port("Left", "左操作数", ToolPortValueKind.Any, groupName: "条件1"),
                    Port("Right", "右操作数", ToolPortValueKind.Any, groupName: "条件1"),
                    Port("Left2", "左操作数（第二条件）", ToolPortValueKind.Any, groupName: "条件2"),
                    Port("Right2", "右操作数（第二条件）", ToolPortValueKind.Any, groupName: "条件2")
                },
                new[]
                {
                    Port("Result", "条件结果", ToolPortValueKind.Boolean, groupName: "结果")
                },
                () => JObjectFactory.Condition());

            yield return new VisionToolDescriptor(
                ToolTypeIds.Loop, "控制", "循环",
                new[] { "For", "Loop" },
                new[]
                {
                    Port("Start", "起始值", ToolPortValueKind.Number, groupName: "边界"),
                    Port("End", "结束值", ToolPortValueKind.Number, groupName: "边界")
                },
                new[]
                {
                    Port("Index", "当前索引", ToolPortValueKind.Number, groupName: "循环"),
                    Port("Result", "当前索引结果", ToolPortValueKind.Number, groupName: "循环")
                },
                () => JObjectFactory.Loop());

            yield return new VisionToolDescriptor(
                ToolTypeIds.Assign, "数据", "变量赋值",
                new[] { "Set", "Assign" },
                new[]
                {
                    Port("Value", "赋值输入", ToolPortValueKind.Any, groupName: "输入")
                },
                new[]
                {
                    Port("Result", "赋值结果", ToolPortValueKind.Any, groupName: "结果")
                },
                () => JObjectFactory.Assign());

            yield return new VisionToolDescriptor(
                ToolTypeIds.DataCompute, "数据", "数据计算",
                new[] { "公式", "Compute", "DataCompute" },
                new[]
                {
                    Port("Value", "输入值", ToolPortValueKind.Any, groupName: "输入")
                },
                new[]
                {
                    Port("Result", "结果", ToolPortValueKind.Number, groupName: "结果")
                },
                () => JObjectFactory.DataCompute());

            yield return new VisionToolDescriptor(
                ToolTypeIds.Delay, "控制", "延时",
                new[] { "等待", "Delay" },
                new[]
                {
                    Port("Duration", "延时", ToolPortValueKind.Number, "ms", "参数")
                },
                null,
                () => JObjectFactory.Delay());
        }

        private static PortDescriptor Port(
            string name,
            string displayName,
            ToolPortValueKind kind,
            string unit = null,
            string groupName = null,
            bool isConditional = false)
        {
            return new PortDescriptor(name, displayName, kind, unit, isConditional, groupName);
        }

        /// <summary>集中提供各内置工具的默认参数模板，避免污染描述构造逻辑。</summary>
        private static class JObjectFactory
        {
            public static JObject Camera()
            {
                return new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = string.Empty,
                    ["mFilePath"] = string.Empty,
                    ["mCameraNo"] = "None",
                    ["mForRead"] = true,
                    ["mShowHText"] = false,
                    ["mScreen"] = 0,
                    ["index"] = 0,
                    ["mLikeDistCal"] = "数据链接",
                    ["mLikeMeasCal"] = "数据链接"
                };
            }

            public static JObject Matching()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mModelType"] = "形状模板",
                    ["mMinScore"] = 0.6,
                    ["mMathNumb"] = 1,
                    ["mRoiList"] = new JObject()
                };
            }

            public static JObject PositionCorrection()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mCoordName"] = "数据链接",
                    ["mAngleInDegrees"] = true,
                    ["mCorrectImage"] = true,
                    ["mUseCoord"] = true,
                    ["mMaxOffsetX"] = 0.0,
                    ["mMaxOffsetY"] = 0.0,
                    ["mMaxOffsetPhi"] = 0.0,
                    ["mPositionX"] = "0",
                    ["mPositionY"] = "0",
                    ["mPositionPhi"] = "0"
                };
            }

            public static JObject MeasureCircle()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mCoordName"] = "数据链接",
                    ["mIntCircle"] = new JObject(),
                    ["mMeasInfo"] = new JObject()
                };
            }

            public static JObject BuildPp()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mPointX1"] = string.Empty,
                    ["mPointY1"] = string.Empty,
                    ["mPointX2"] = string.Empty,
                    ["mPointY2"] = string.Empty
                };
            }

            public static JObject CreateRoi()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mCoordName"] = "数据链接",
                    ["mROIType"] = 1,
                    ["mCropImage"] = true,
                    ["mIntCircle"] = new JObject(),
                    ["mCentreX"] = "数据链接",
                    ["mCentreY"] = "数据链接"
                };
            }

            public static JObject LumaCheck()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["mRoi"] = string.Empty,
                    ["mMinThreshod"] = 0.0,
                    ["mMaxThreshod"] = 255.0
                };
            }

            public static JObject MeasureCalib()
            {
                return new JObject
                {
                    ["mImages"] = string.Empty,
                    ["BoardType"] = 0,
                    ["Threshold"] = 60.0,
                    ["Distance"] = 1.0
                };
            }

            public static JObject CalibCoord()
            {
                return new JObject { ["mImages"] = string.Empty };
            }

            public static JObject AffineTransform()
            {
                return new JObject
                {
                    ["mFormX"] = "0",
                    ["mFormY"] = "0",
                    ["mFormR"] = "0",
                    ["mToX"] = "0",
                    ["mToY"] = "0",
                    ["mToR"] = "0",
                    ["mMapPointX"] = "数据链接",
                    ["mMapPointY"] = "数据链接"
                };
            }

            public static JObject Condition()
            {
                return new JObject
                {
                    ["mFuncStr1"] = string.Empty,
                    ["mFuncType1"] = "等于",
                    ["mFuncData1"] = string.Empty
                };
            }

            public static JObject Loop()
            {
                return new JObject();
            }

            public static JObject Assign()
            {
                return new JObject { ["target"] = string.Empty, ["value"] = 0.0 };
            }

            public static JObject DataCompute()
            {
                return new JObject { ["expression"] = "0" };
            }

            public static JObject Delay()
            {
                return new JObject { ["durationMs"] = 100 };
            }
        }
    }
}
