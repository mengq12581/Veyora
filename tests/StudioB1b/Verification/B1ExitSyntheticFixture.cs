using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;

using Newtonsoft.Json.Linq;

using Veyora.Devices;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;
using Veyora.Studio.B1b.Tests;
using Veyora.Studio.Wpf.Services;

namespace Veyora.StudioB1b.Verification
{
    /// <summary>
    /// B-1 出关验收线 A 合成夹具：
    /// 1) 在本次 <see cref="StudioTestEnv.RunRoot"/> 隔离临时目录下生成确定性 320×240 暗底亮圆灰度图，
    ///    确保 MeasureCircle 稳定找到圆、LumaCheck 稳定得到可复现的亮度均值；
    /// 2) 从空白通用 v3 工程（schemaVersion 3、零 6418 数据）出发，经真实 <see cref="PlatformToolRegistry"/>
    ///    工具目录的默认参数模板构造顶层 5 算子通用流程 Camera → MeasureCircle → LumaCheck → DataCompute → Condition，
    ///    所有节点使用合法 n_XXXX 永久 ID 与 @n_XXXX:端口 数据引用；
    /// 3) 提供缺图、断链、条件 NG 三类标准故障注入方法：每次注入都在独立克隆上修改，绝不损坏原始流程。
    /// </summary>
    internal sealed class B1ExitSyntheticFixture : IDisposable
    {
        /// <summary>合成灰度图宽度（像素）。</summary>
        public const int ImageWidth = 320;

        /// <summary>合成灰度图高度（像素）。</summary>
        public const int ImageHeight = 240;

        /// <summary>亮圆中心列坐标（像素，水平对称中轴）。</summary>
        public const double CircleCenterXPx = (ImageWidth - 1) / 2.0;

        /// <summary>亮圆中心行坐标（像素，垂直对称中轴）。</summary>
        public const double CircleCenterYPx = (ImageHeight - 1) / 2.0;

        /// <summary>亮圆标称半径（像素）。</summary>
        public const double CircleRadiusPx = 40.0;

        /// <summary>背景灰度值。</summary>
        public const byte BackgroundGray = 30;

        /// <summary>亮圆前景灰度值。</summary>
        public const byte ForegroundGray = 180;

        /// <summary>合成图像文件名（位于夹具临时目录 images 子目录）。</summary>
        public const string SyntheticImageFileName = "synthetic-circle.png";

        /// <summary>缺图故障注入目标文件名（位于 images 子目录，该文件永不创建）。</summary>
        public const string MissingImageFileName = "missing-for-fault-01.png";

        /// <summary>验收线 A 主流程名称。</summary>
        public const string AcceptanceFlowName = "验收线A流程";

        /// <summary>重载压测第二流程名称（用于切换流程页签）。</summary>
        public const string AuxiliaryFlowName = "辅助流程";

        /// <summary>合成工程名称。</summary>
        public const string ProjectName = "B1出关验收合成工程";

        /// <summary>Camera 节点永久 ID。</summary>
        public const string CameraNodeId = "n_0001";

        /// <summary>MeasureCircle 节点永久 ID。</summary>
        public const string MeasureCircleNodeId = "n_0002";

        /// <summary>LumaCheck 节点永久 ID。</summary>
        public const string LumaCheckNodeId = "n_0003";

        /// <summary>DataCompute 节点永久 ID。</summary>
        public const string DataComputeNodeId = "n_0004";

        /// <summary>Condition 节点永久 ID。</summary>
        public const string ConditionNodeId = "n_0005";

        /// <summary>Condition Then 分支内下游计算节点永久 ID（验证条件 NG 时分支被跳过）。</summary>
        public const string DownstreamBranchNodeId = "n_0006";

        /// <summary>辅助流程节点永久 ID（跨流程唯一）。</summary>
        public const string AuxiliaryComputeNodeId = "n_0101";

        /// <summary>断链故障注入使用的悬空节点 ID（工程内不存在该节点）。</summary>
        public const string BrokenReferenceNodeId = "n_9999";

        /// <summary>Camera 节点显示名。</summary>
        public const string CameraNodeName = "图像采集0";

        /// <summary>MeasureCircle 节点显示名。</summary>
        public const string MeasureCircleNodeName = "测圆0";

        /// <summary>LumaCheck 节点显示名。</summary>
        public const string LumaCheckNodeName = "亮度检查0";

        /// <summary>DataCompute 节点显示名。</summary>
        public const string DataComputeNodeName = "数据计算0";

        /// <summary>Condition 节点显示名。</summary>
        public const string ConditionNodeName = "条件0";

        /// <summary>Condition Then 分支下游计算节点显示名。</summary>
        public const string DownstreamBranchNodeName = "下游计算0";

        /// <summary>辅助流程节点显示名。</summary>
        public const string AuxiliaryComputeNodeName = "辅助计算0";

        /// <summary>断链故障注入的稳定错误码（schemaVersion 3 悬空节点 ID 引用）。</summary>
        public const string NodeRefUnresolvedErrorCode = "PARAM_NODE_REF_UNRESOLVED";

        /// <summary>数据计算节点在亮度均值上的固定偏移。</summary>
        public const double DataComputeOffset = 1.5;

        /// <summary>条件 OK 分支阈值（计算值大于该阈值）。</summary>
        public const double ConditionThresholdOk = 10.0;

        /// <summary>条件 NG 故障注入阈值（远高于实际计算值，使条件求值为 false）。</summary>
        public const double ConditionThresholdNg = 999999.0;

        /// <summary>缺图故障注入的稳定错误码（真实设备层常量 <see cref="CameraErrorCodes.FileNotFound"/>）。</summary>
        public const string MissingImageErrorCode = CameraErrorCodes.FileNotFound;

        /// <summary>Camera.Image → MeasureCircle 引用文本（@n_0001:Image）。</summary>
        public static readonly string CameraImageReference = NodeIds.FormatReference(CameraNodeId, PlatformFlowPorts.Image);

        /// <summary>LumaCheck.Mean → DataCompute 表达式引用文本（@n_0003:Mean）。</summary>
        public static readonly string LumaMeanReference = NodeIds.FormatReference(LumaCheckNodeId, PlatformFlowPorts.Mean);

        /// <summary>DataCompute.Result → Condition 引用文本（@n_0004:Result）。</summary>
        public static readonly string DataComputeResultReference = NodeIds.FormatReference(DataComputeNodeId, PlatformFlowPorts.Result);

        /// <summary>断链故障注入引用文本（@n_9999:Image）。</summary>
        public static readonly string BrokenReferenceLink = NodeIds.FormatReference(BrokenReferenceNodeId, PlatformFlowPorts.Image);

        private readonly IReadOnlyDictionary<string, VisionToolDescriptor> _descriptors;
        private bool _disposed;

        /// <summary>
        /// 创建夹具：在本次运行根下创建独立临时工程目录，并落盘确定性合成灰度图；
        /// 同时从真实平台注册表读取工具默认参数模板与描述，供构造验收线 A 流程复用。
        /// </summary>
        public B1ExitSyntheticFixture()
        {
            ProjectDirectory = StudioTestEnv.CreateTempDirectory("b1exit-fixture");
            ImageDirectory = Path.Combine(ProjectDirectory, "images");
            Directory.CreateDirectory(ImageDirectory);
            AbsoluteImagePath = Path.Combine(ImageDirectory, SyntheticImageFileName);

            byte[] pixels = BuildSyntheticPixels();
            SyntheticPixels = pixels;
            ExpectedMeanGray = ComputeExpectedMeanGray(pixels);
            _descriptors = LoadCatalogDescriptors();
            WriteSyntheticImage(pixels, AbsoluteImagePath);
        }

        /// <summary>本次夹具独占的 E 盘临时工程基准目录（位于运行根 tmp\tests 之下）。</summary>
        public string ProjectDirectory { get; }

        /// <summary>合成图所在目录（&lt;ProjectDirectory&gt;\images）。</summary>
        public string ImageDirectory { get; }

        /// <summary>合成图绝对路径。</summary>
        public string AbsoluteImagePath { get; }

        /// <summary>缺图故障注入目标绝对路径（保证不存在）。</summary>
        public string MissingImageAbsolutePath
        {
            get { return Path.Combine(ImageDirectory, MissingImageFileName); }
        }

        /// <summary>合成图确定性像素缓冲区（宽度 × 高度，Mono8）。</summary>
        public byte[] SyntheticPixels { get; }

        /// <summary>由像素缓冲区直接算出的灰度算术平均值，用于校验 LumaCheck 的 Mean 输出。</summary>
        public double ExpectedMeanGray { get; }

        /// <summary>构造确定性暗底亮圆 Mono8 像素缓冲区（背景 30，圆内 180，圆半径 40，中心位于对称中轴）。</summary>
        public static byte[] BuildSyntheticPixels()
        {
            byte[] data = new byte[ImageWidth * ImageHeight];
            for (int row = 0; row < ImageHeight; row++)
            {
                for (int col = 0; col < ImageWidth; col++)
                {
                    double dx = col - CircleCenterXPx;
                    double dy = row - CircleCenterYPx;
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    data[(row * ImageWidth) + col] = (byte)(distance <= CircleRadiusPx ? ForegroundGray : BackgroundGray);
                }
            }

            return data;
        }

        /// <summary>按像素缓冲区计算算术平均灰度（与 HALCON Intensity 的定义域均值口径一致）。</summary>
        public static double ComputeExpectedMeanGray(byte[] pixels)
        {
            if (pixels == null)
            {
                throw new ArgumentNullException(nameof(pixels));
            }

            if (pixels.Length == 0)
            {
                throw new ArgumentException("像素缓冲区不能为空。", nameof(pixels));
            }

            long sum = 0;
            for (int i = 0; i < pixels.Length; i++)
            {
                sum += pixels[i];
            }

            return (double)sum / pixels.Length;
        }

        /// <summary>构造空白通用 v3 工程文档（schemaVersion 3、无流程、无 6418 工站数据）。</summary>
        public ProjectDocument<JObject> CreateBlankV3Project()
        {
            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Metadata = new ProjectMetadata { Name = ProjectName };
            return document;
        }

        /// <summary>
        /// 构造验收线 A 五算子顶层通用流程：Camera → MeasureCircle → LumaCheck → DataCompute → Condition。
        /// Condition 的 Then 分支内挂 1 个纯通用内置下游计算节点（n_0006），用于验证条件 NG 时下游未执行。
        /// 每次调用都通过真实平台工具目录的默认参数模板重新生成全新实例。
        /// </summary>
        public ProjectFlow<JObject> CreateAcceptanceFlow()
        {
            var flow = new ProjectFlow<JObject> { Name = AcceptanceFlowName };
            flow.Nodes.Add(CreateCameraNode());
            flow.Nodes.Add(CreateMeasureCircleNode());
            flow.Nodes.Add(CreateLumaCheckNode());
            flow.Nodes.Add(CreateDataComputeNode());
            flow.Nodes.Add(CreateConditionNode());
            return flow;
        }

        /// <summary>构造辅助流程（单个通用内置 DataCompute 节点），供重载压测切换流程页签。</summary>
        public ProjectFlow<JObject> CreateAuxiliaryFlow()
        {
            var flow = new ProjectFlow<JObject> { Name = AuxiliaryFlowName };
            JObject parameters = CreateDefaultParameters(ToolTypeIds.DataCompute);
            parameters["expression"] = "1 + 2";
            flow.Nodes.Add(new ProjectNode
            {
                Id = AuxiliaryComputeNodeId,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = AuxiliaryComputeNodeName,
                Parameters = parameters
            });
            return flow;
        }

        /// <summary>构造仅含验收线 A 流程的通用 v3 工程文档。</summary>
        public ProjectDocument<JObject> CreateAcceptanceDocument()
        {
            ProjectDocument<JObject> document = CreateBlankV3Project();
            document.Flows.Add(CreateAcceptanceFlow());
            return document;
        }

        /// <summary>构造重载压测用通用 v3 工程文档（验收线 A 流程 + 辅助流程）。</summary>
        public ProjectDocument<JObject> CreateStressDocument()
        {
            ProjectDocument<JObject> document = CreateBlankV3Project();
            document.Flows.Add(CreateAcceptanceFlow());
            document.Flows.Add(CreateAuxiliaryFlow());
            return document;
        }

        /// <summary>
        /// 故障 1（缺图）：克隆验收线 A 流程，仅把 Camera 的离线图像路径改为不存在的文件；
        /// 运行期应由 Camera 返回 <see cref="OperationFailureKind.DeviceFault"/> 与 <see cref="MissingImageErrorCode"/>。
        /// </summary>
        public ProjectFlow<JObject> CreateMissingImageFlow()
        {
            ProjectFlow<JObject> flow = CloneFlow(CreateAcceptanceFlow());
            ProjectNode camera = FindTopLevelNode(flow, CameraNodeId);
            camera.Parameters["mImagePath"] = MissingImageAbsolutePath;
            return flow;
        }

        /// <summary>
        /// 故障 2（断链）：克隆验收线 A 流程，仅把 MeasureCircle 的 mImages 改为悬空引用 @n_9999:Image；
        /// 运行期应由 MeasureCircle 返回 <see cref="OperationFailureKind.ValidationError"/> 与 <see cref="NodeRefUnresolvedErrorCode"/>。
        /// </summary>
        public ProjectFlow<JObject> CreateBrokenLinkFlow()
        {
            ProjectFlow<JObject> flow = CloneFlow(CreateAcceptanceFlow());
            ProjectNode measureCircle = FindTopLevelNode(flow, MeasureCircleNodeId);
            measureCircle.Parameters["mImages"] = BrokenReferenceLink;
            return flow;
        }

        /// <summary>
        /// 故障 3（条件 NG）：克隆验收线 A 流程，仅把 Condition 阈值抬高到远大于实际计算值；
        /// 运行期 Condition 自身成功但 ConditionOutcome == false，Then 分支下游节点应未执行。
        /// </summary>
        public ProjectFlow<JObject> CreateConditionNgFlow()
        {
            ProjectFlow<JObject> flow = CloneFlow(CreateAcceptanceFlow());
            ProjectNode condition = FindTopLevelNode(flow, ConditionNodeId);
            condition.Parameters["mFuncData1"] = ConditionThresholdNg.ToString("0", CultureInfo.InvariantCulture);
            return flow;
        }

        /// <summary>构造仅含缺图故障流程的工程文档（独立克隆，可安全保存或运行）。</summary>
        public ProjectDocument<JObject> CreateMissingImageDocument()
        {
            return WrapFlow(CreateMissingImageFlow());
        }

        /// <summary>构造仅含断链故障流程的工程文档（独立克隆，可安全保存或运行）。</summary>
        public ProjectDocument<JObject> CreateBrokenLinkDocument()
        {
            return WrapFlow(CreateBrokenLinkFlow());
        }

        /// <summary>构造仅含条件 NG 故障流程的工程文档（独立克隆，可安全保存或运行）。</summary>
        public ProjectDocument<JObject> CreateConditionNgDocument()
        {
            return WrapFlow(CreateConditionNgFlow());
        }

        /// <summary>构造运行期环境覆盖表：把 ProjectBaseDirectory 指向本夹具临时工程目录，供 Camera 解析相对图像路径。</summary>
        public FlowRunOverrides CreateFlowRunOverrides()
        {
            var ambient = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [PlatformAmbientKeys.ProjectBaseDirectory] = ProjectDirectory
            };
            return new FlowRunOverrides(null, ambient);
        }

        /// <summary>
        /// 在调用方已创建的真实 <see cref="StudioProjectSessionGateway"/> 会话上替换为验收线 A 合成工程内容
        /// （可选附加辅助流程），返回同一会话引用供调用方保存 .VY 或重载压测复用。
        /// </summary>
        public StudioProjectSessionData CreateGatewaySession(StudioProjectSessionGateway gateway, bool includeAuxiliaryFlow)
        {
            if (gateway == null)
            {
                throw new ArgumentNullException(nameof(gateway));
            }

            StudioProjectSessionData session = gateway.CreateNew();
            session.Document.Metadata = new ProjectMetadata { Name = ProjectName };
            session.Document.Flows.Clear();
            session.Document.Flows.Add(CreateAcceptanceFlow());
            if (includeAuxiliaryFlow)
            {
                session.Document.Flows.Add(CreateAuxiliaryFlow());
            }

            return session;
        }

        /// <summary>释放夹具临时目录（仅清理本次运行根 tmp\tests 之下的自建目录）。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StudioTestEnv.DeleteDirectoryQuietly(ProjectDirectory);
        }

        private ProjectNode CreateCameraNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.Camera);
            parameters["mImageSource"] = "指定图像";
            // 使用本次运行根下的绝对路径：工程包关闭重开、切换工程基准目录后仍可离线稳定回放同一张合成图。
            parameters["mImagePath"] = AbsoluteImagePath;
            parameters["mFilePath"] = ImageDirectory;
            parameters["mForRead"] = true;
            return new ProjectNode
            {
                Id = CameraNodeId,
                ToolTypeId = ToolTypeIds.Camera,
                Name = CameraNodeName,
                Parameters = parameters
            };
        }

        private ProjectNode CreateMeasureCircleNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.MeasureCircle);
            parameters["mImages"] = CameraImageReference;
            parameters["mCoordName"] = PlatformFlowHelpers.LinkSentinel;
            parameters["mIntCircle"] = new JObject
            {
                ["CenterX"] = CircleCenterXPx,
                ["CenterY"] = CircleCenterYPx,
                ["Radius"] = CircleRadiusPx,
                ["StartPhi"] = 0.0,
                ["EndPhi"] = 360.0,
                ["PointOrder"] = "positive",
                ["Color"] = "cyan",
                ["Status"] = true,
                ["Type"] = 0
            };
            parameters["mMeasInfo"] = new JObject
            {
                ["Length1"] = 10.0,
                ["Length2"] = 3.0,
                ["MeasDis"] = 5.0,
                ["PointsOrder"] = 0,
                ["Threshold"] = 18.0
            };
            parameters["m_IsCorrect"] = false;
            return new ProjectNode
            {
                Id = MeasureCircleNodeId,
                ToolTypeId = ToolTypeIds.MeasureCircle,
                Name = MeasureCircleNodeName,
                Parameters = parameters
            };
        }

        private ProjectNode CreateLumaCheckNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.LumaCheck);
            parameters["mImages"] = CameraImageReference;
            parameters["mRoi"] = CameraImageReference;
            parameters["mMinThreshod"] = 0.0;
            parameters["mMaxThreshod"] = 255.0;
            return new ProjectNode
            {
                Id = LumaCheckNodeId,
                ToolTypeId = ToolTypeIds.LumaCheck,
                Name = LumaCheckNodeName,
                Parameters = parameters
            };
        }

        private ProjectNode CreateDataComputeNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.DataCompute);
            parameters["expression"] = LumaMeanReference + " + " + DataComputeOffset.ToString("0.0", CultureInfo.InvariantCulture);
            return new ProjectNode
            {
                Id = DataComputeNodeId,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = DataComputeNodeName,
                Parameters = parameters
            };
        }

        private ConditionBlockNode CreateConditionNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.Condition);
            parameters["mFuncStr1"] = DataComputeResultReference;
            parameters["mFuncType1"] = "大于";
            parameters["mFuncData1"] = ConditionThresholdOk.ToString("0", CultureInfo.InvariantCulture);
            var condition = new ConditionBlockNode
            {
                Id = ConditionNodeId,
                Name = ConditionNodeName,
                Parameters = parameters
            };
            condition.Then.Add(CreateDownstreamBranchNode());
            return condition;
        }

        private ProjectNode CreateDownstreamBranchNode()
        {
            JObject parameters = CreateDefaultParameters(ToolTypeIds.DataCompute);
            parameters["expression"] = DataComputeResultReference + " * 2";
            return new ProjectNode
            {
                Id = DownstreamBranchNodeId,
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = DownstreamBranchNodeName,
                Parameters = parameters
            };
        }

        private JObject CreateDefaultParameters(string toolTypeId)
        {
            VisionToolDescriptor descriptor;
            if (!_descriptors.TryGetValue(toolTypeId, out descriptor))
            {
                throw new InvalidOperationException("真实平台工具目录缺少预期工具描述：" + toolTypeId);
            }

            return descriptor.CreateDefaultParameters() ?? new JObject();
        }

        private ProjectDocument<JObject> WrapFlow(ProjectFlow<JObject> flow)
        {
            ProjectDocument<JObject> document = CreateBlankV3Project();
            document.Flows.Add(flow);
            return document;
        }

        private static ProjectFlow<JObject> CloneFlow(ProjectFlow<JObject> flow)
        {
            // 借助工程文档严格读写往返克隆流程（含 ConditionBlockNode 多态与 nested 分支），确保克隆体与原始流程完全隔离。
            ProjectDocument<JObject> envelope = ProjectJson.CreateNodeIdentityDocument<JObject>();
            envelope.Flows.Add(flow);
            ProjectDocument<JObject> cloned = ProjectJson.Read<JObject>(ProjectJson.Write(envelope));
            return cloned.Flows.Single();
        }

        private static ProjectNode FindTopLevelNode(ProjectFlow<JObject> flow, string nodeId)
        {
            ProjectNode node = flow.Nodes.FirstOrDefault(item => item != null && string.Equals(item.Id, nodeId, StringComparison.Ordinal));
            if (node == null)
            {
                throw new InvalidOperationException("验收线 A 流程缺少预期顶层节点：" + nodeId);
            }

            return node;
        }

        private static IReadOnlyDictionary<string, VisionToolDescriptor> LoadCatalogDescriptors()
        {
            using (var modelCache = new HalconModelCache())
            {
                PlatformToolRegistry registry = PlatformToolRegistry.Create(null, modelCache, null);
                var map = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
                foreach (VisionToolDescriptor descriptor in registry.Descriptors)
                {
                    map[descriptor.ToolTypeId] = descriptor;
                }

                return map;
            }
        }

        private static void WriteSyntheticImage(byte[] pixels, string path)
        {
            // 纯托管 WPF 8 位灰度 PNG 编码（测试工程不直接引用 visiondotnet，故不依赖 HALCON 写图）；
            // 像素值无损落盘，HALCON read_image 读回后仍为 1 通道 byte 图像且灰度逐像素一致。
            BitmapSource bitmap = BitmapSource.Create(
                ImageWidth,
                ImageHeight,
                96.0,
                96.0,
                PixelFormats.Gray8,
                null,
                pixels,
                ImageWidth);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                throw new InvalidOperationException("合成图未成功落盘：" + path);
            }
        }
    }
}
