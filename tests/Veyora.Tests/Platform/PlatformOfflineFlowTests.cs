using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HalconDotNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Platform.FlowAdapters;

namespace Veyora.Tests.Platform
{
    /// <summary>
    /// B-0 离线平台方案回归：不引用 Veyora.Station6418.Domain，仅靠 Veyora.Platform + Veyora.Flow
    /// 完成工具注册、保存、重开与运行，并用外部示例工具验证开放扩展接口无需改动内核。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class PlatformOfflineFlowTests
    {
        private const string MockToolTypeId = "Sample.MockCustomTool";
        private const string SandboxImageSubDirectory = "images";
        private const string SandboxImageFileName = "synthetic-circle.png";
        private const string ProjectFileName = "offline-generic.rvproj.json";

        [TestMethod]
        public async Task OfflineSolution_Without6418Extension_RegistersSavesReopensAndRuns()
        {
            string workDirectory = PlatformTestKit.CreateTempDirectory("platform");
            try
            {
                PlatformTestKit.CreateSyntheticCircleImage(
                    Path.Combine(workDirectory, SandboxImageSubDirectory), SandboxImageFileName, 256, 40.0);
                ProjectDocument<JObject> document = BuildGenericDocument();
                string projectPath = Path.Combine(workDirectory, ProjectFileName);

                ProjectJson.WriteFile(projectPath, document);
                string savedText = File.ReadAllText(projectPath);
                StringAssert.Contains(savedText, "\"schemaVersion\": 2");
                StringAssert.Contains(savedText, "\"ToolTypeId\": \"Camera\"");
                StringAssert.Contains(savedText, "\"ToolTypeId\": \"" + MockToolTypeId + "\"");
                Assert.IsFalse(savedText.Contains("\"Kind\""), "v2 工程不得再写出封闭的 Kind 枚举字段。");

                ProjectDocument<JObject> reopened = ProjectJson.ReadFile<JObject>(projectPath);
                Assert.IsNull(reopened.Flows.Single().Station, "通用离线方案不应携带 6418 工站数据。");
                Assert.AreEqual(ProjectJson.Write(document), ProjectJson.Write(reopened), "保存重开必须保持确定性往返。");
                Assert.AreEqual(savedText, ProjectJson.Write(reopened));

                var trackingImageService = new GuardTrackingImageService(new HalconImageService());
                var module = new MockCustomToolModule();
                RunOutcome outcome;
                using (var modelCache = new HalconModelCache())
                {
                    PlatformToolRegistry platform = PlatformToolRegistry.Create(
                        new PlatformFlowDependencies { ImageService = trackingImageService },
                        modelCache,
                        workDirectory);
                    Assert.IsFalse(platform.TryGetHandler("ScrewResult", out _), "未加载 6418 扩展包时不得注册 ScrewResult。");
                    Assert.IsFalse(platform.TryGetDescriptor("ScrewResult", out _), "通用平台目录不得内置 6418 专用工具。");
                    Assert.IsTrue(platform.TryGetDescriptor(ToolTypeIds.Camera, out _));
                    Assert.IsTrue(platform.TryGetDescriptor(ToolTypeIds.MeasureCircle, out _));
                    Assert.IsTrue(platform.TryGetDescriptor(ToolTypeIds.LumaCheck, out _));
                    Assert.IsTrue(platform.TryGetParameterBinder(ToolTypeIds.Camera, out _));

                    platform.RegisterModule(module);
                    Assert.IsTrue(platform.TryGetDescriptor(MockToolTypeId, out VisionToolDescriptor mockDescriptor));
                    Assert.AreEqual("示例", mockDescriptor.Category);
                    Assert.AreEqual("QA 自定义示例", mockDescriptor.DisplayName);
                    CollectionAssert.Contains(mockDescriptor.Aliases.ToList(), "mock");
                    Assert.AreEqual(1, mockDescriptor.Outputs.Count);
                    Assert.IsNotNull(mockDescriptor.CreateDefaultParameters());

                    Assert.IsTrue(platform.TryGetParameterBinder(MockToolTypeId, out IToolParameterBinder mockBinder));
                    Assert.IsTrue(platform.TryGetEditorFactory(MockToolTypeId, out IOperatorEditorFactory mockEditorFactory));
                    object editor = mockEditorFactory.CreateEditor(FindNode(reopened, "自定义工具0"));
                    Assert.IsNotNull(editor);
                    Assert.IsFalse(typeof(IOperatorEditorFactory).Assembly.GetReferencedAssemblies()
                        .Any(name => name.Name.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name.Name, "WindowsBase", StringComparison.OrdinalIgnoreCase)),
                        "参数编辑器注册接口不得把 WPF 依赖带入内核。");
                    Assert.IsFalse(typeof(PlatformToolRegistry).Assembly.GetReferencedAssemblies()
                        .Any(name => name.Name.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(name.Name, "WindowsBase", StringComparison.OrdinalIgnoreCase)),
                        "平台装配层不得引入 WPF 依赖。");

                    Assert.IsTrue(platform.ParameterBinders.Bind(FindNode(reopened, "自定义工具0")).IsSuccess);
                    Assert.IsFalse(platform.ParameterBinders.Bind(new ProjectNode
                    {
                        ToolTypeId = "Acme.UnregisteredTool",
                        Name = "未注册工具0",
                        Parameters = new JObject()
                    }).IsSuccess);

                    var overrides = new FlowRunOverrides(
                        null,
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            [PlatformAmbientKeys.ProjectBaseDirectory] = workDirectory
                        });
                    using (var executor = new FlowExecutor(platform.Handlers, null))
                    {
                        OperationResult<FlowRunReport> run = await executor.ExecuteFlowAsync(
                            reopened.Flows.Single(),
                            new FlowExecutionOptions(NodeFailurePolicy.StopOnFailure, overrides, "offline-generic"),
                            CancellationToken.None);
                        Assert.IsTrue(run.IsSuccess, run.Message);
                        FlowRunReport report = run.Value;
                        Assert.AreEqual(6, report.NodeReports.Count(r => r.WasExecuted));

                        double centerX;
                        double centerY;
                        double radius;
                        Assert.IsTrue(executor.DataBus.TryGet<double>("圆心测量0", PlatformFlowPorts.CenterX, out centerX));
                        Assert.IsTrue(executor.DataBus.TryGet<double>("圆心测量0", PlatformFlowPorts.CenterY, out centerY));
                        Assert.IsTrue(executor.DataBus.TryGet<double>("圆心测量0", PlatformFlowPorts.Radius, out radius));
                        Assert.AreEqual(127.5, centerX, 1.0);
                        Assert.AreEqual(127.5, centerY, 1.0);
                        Assert.AreEqual(40.0, radius, 1.0);

                        double mean;
                        double computed;
                        double customResult;
                        Assert.IsTrue(executor.DataBus.TryGet<double>("亮度检查0", PlatformFlowPorts.Mean, out mean));
                        Assert.IsTrue(mean > 30.0 && mean < 180.0);
                        Assert.IsTrue(executor.DataBus.TryGet<double>("数据计算0", "Result", out computed));
                        Assert.AreEqual(mean + 1.5, computed, 1e-9);
                        Assert.IsTrue(executor.DataBus.TryGet<double>("自定义工具0", "Result", out customResult));
                        Assert.AreEqual((mean + 1.5) * 2.5, customResult, 1e-9);

                        NodeExecutionReport conditionReport;
                        Assert.IsTrue(report.TryGetNodeReport("条件0", out conditionReport));
                        Assert.AreEqual(true, conditionReport.ConditionOutcome);
                        NodeExecutionReport customReport;
                        Assert.IsTrue(report.TryGetNodeReport("自定义工具0", out customReport));
                        Assert.IsTrue(customReport.WasExecuted && customReport.Result.IsSuccess);
                        Assert.AreEqual(MockToolTypeId, customReport.ToolTypeId);
                        outcome = new RunOutcome(mean, computed, customResult, module.HandlerInvocations);
                    }
                }

                Assert.AreEqual(1, outcome.HandlerInvocations);
                Assert.AreEqual(0, trackingImageService.ActiveGuards, "离线运行结束后不得残留 HALCON 图像守卫。");
            }
            finally
            {
                PlatformTestKit.DeleteDirectoryIfExists(workDirectory);
            }
        }

        [TestMethod]
        public void CustomToolModule_DuplicateRegistrationIsRejected()
        {
            using (var modelCache = new HalconModelCache())
            {
                PlatformToolRegistry platform = PlatformToolRegistry.Create(null, modelCache, null);
                platform.RegisterModule(new MockCustomToolModule());
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(new MockCustomToolModule()));
                Assert.ThrowsException<InvalidOperationException>(() => platform.RegisterModule(new DuplicateMockCustomToolModule()));
            }
        }

        [TestMethod]
        public void ToolTypeIds_ValidateStableOpenIdentifiers()
        {
            Assert.IsTrue(ToolTypeIds.IsValid("Camera"));
            Assert.IsTrue(ToolTypeIds.IsValid("Acme.Custom-Tool_1"));
            Assert.IsFalse(ToolTypeIds.IsValid(null));
            Assert.IsFalse(ToolTypeIds.IsValid(string.Empty));
            Assert.IsFalse(ToolTypeIds.IsValid("13"));
            Assert.IsFalse(ToolTypeIds.IsValid("has space"));
            Assert.IsFalse(ToolTypeIds.IsValid("bad/slash"));
            Assert.IsTrue(ToolTypeIds.IsLegacySchemaV1Kind("ScrewResult"));
            Assert.IsTrue(ToolTypeIds.IsLegacySchemaV1Kind("Condition"));
            Assert.IsFalse(ToolTypeIds.IsLegacySchemaV1Kind("Acme.Custom"));
        }

        private static ProjectDocument<JObject> BuildGenericDocument()
        {
            var flow = new ProjectFlow<JObject> { Name = "通用离线流程" };
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像",
                    ["mImagePath"] = SandboxImageSubDirectory + "/" + SandboxImageFileName,
                    ["mFilePath"] = SandboxImageSubDirectory,
                    ["mForRead"] = true,
                    ["mShowHText"] = false,
                    ["mScreen"] = 0,
                    ["index"] = 0,
                    ["mCameraNo"] = "None",
                    ["mLikeDistCal"] = "数据链接",
                    ["mLikeMeasCal"] = "数据链接"
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.MeasureCircle,
                Name = "圆心测量0",
                Parameters = new JObject
                {
                    ["mImages"] = "图像采集0:Image",
                    ["mCoordName"] = "数据链接",
                    ["mIntCircle"] = new JObject
                    {
                        ["CenterX"] = 127.5,
                        ["CenterY"] = 127.5,
                        ["Radius"] = 40.0,
                        ["StartPhi"] = 0.0,
                        ["EndPhi"] = 360.0,
                        ["PointOrder"] = "positive",
                        ["Color"] = "cyan",
                        ["Status"] = true,
                        ["Type"] = 0
                    },
                    ["mMeasInfo"] = new JObject
                    {
                        ["Length1"] = 10.0,
                        ["Length2"] = 3.0,
                        ["MeasDis"] = 5.0,
                        ["PointsOrder"] = 0,
                        ["Threshold"] = 18.0
                    },
                    ["m_IsCorrect"] = false
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.LumaCheck,
                Name = "亮度检查0",
                Parameters = new JObject
                {
                    ["mImages"] = "图像采集0:Image",
                    ["mRoi"] = "图像采集0:Image",
                    ["mMinThreshod"] = 0.0,
                    ["mMaxThreshod"] = 255.0
                }
            });
            flow.Nodes.Add(new ProjectNode
            {
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "数据计算0",
                Parameters = new JObject
                {
                    ["expression"] = "亮度检查0:Mean + 1.5"
                }
            });
            var condition = new ConditionBlockNode
            {
                Name = "条件0",
                Parameters = new JObject
                {
                    ["mFuncStr1"] = "数据计算0:Result",
                    ["mFuncType1"] = "大于",
                    ["mFuncData1"] = "10"
                },
                Then = new List<ProjectNode>
                {
                    new ProjectNode
                    {
                        ToolTypeId = MockToolTypeId,
                        Name = "自定义工具0",
                        Parameters = new JObject
                        {
                            ["input"] = "数据计算0:Result",
                            ["scale"] = 2.5
                        }
                    }
                },
                Else = new List<ProjectNode>()
            };
            flow.Nodes.Add(condition);

            var document = new ProjectDocument<JObject>();
            document.Flows.Add(flow);
            return document;
        }

        private static ProjectNode FindNode(ProjectDocument<JObject> document, string name)
        {
            return PlatformTestKit.Walk(document.Flows.Single().Nodes).First(node => node.Name == name);
        }

        private sealed class RunOutcome
        {
            public RunOutcome(double mean, double computed, double customResult, int handlerInvocations)
            {
                Mean = mean;
                Computed = computed;
                CustomResult = customResult;
                HandlerInvocations = handlerInvocations;
            }

            public double Mean { get; }

            public double Computed { get; }

            public double CustomResult { get; }

            public int HandlerInvocations { get; }
        }

        private sealed class GuardTrackingImageService : IHalconImageService
        {
            private readonly IHalconImageService _inner;
            private readonly List<HalconObjectGuard<HImage>> _guards = new List<HalconObjectGuard<HImage>>();

            public GuardTrackingImageService(IHalconImageService inner)
            {
                _inner = inner;
            }

            public int ActiveGuards
            {
                get
                {
                    lock (_guards)
                    {
                        return _guards.Count(guard => guard.HasValue);
                    }
                }
            }

            public OperationResult<HalconObjectGuard<HImage>> ReadImageFromFile(string path)
            {
                OperationResult<HalconObjectGuard<HImage>> result = _inner.ReadImageFromFile(path);
                if (result.IsSuccess)
                {
                    lock (_guards)
                    {
                        _guards.Add(result.Value);
                    }
                }

                return result;
            }

            public OperationResult<HalconObjectGuard<HImage>> CreateFromMono8Buffer(byte[] data, int width, int height)
            {
                return _inner.CreateFromMono8Buffer(data, width, height);
            }

            public OperationResult WriteLosslessPng(HImage image, string path)
            {
                return _inner.WriteLosslessPng(image, path);
            }
        }

        private sealed class MockCustomToolParams
        {
            public MockCustomToolParams(string inputLink, double scale)
            {
                InputLink = inputLink ?? string.Empty;
                Scale = scale;
            }

            public string InputLink { get; }

            public double Scale { get; }
        }

        private sealed class MockCustomToolBinder : IToolParameterBinder
        {
            public string ToolTypeId
            {
                get { return MockToolTypeId; }
            }

            public OperationResult Bind(ProjectNode node, FlowRunOverrides overrides)
            {
                OperationResult<MockCustomToolParams> typed = BindParams(node, overrides);
                return typed.IsSuccess
                    ? OperationResult.Ok()
                    : OperationResult.Fail(typed.FailureKind, typed.ErrorCode, typed.Message);
            }

            public OperationResult<MockCustomToolParams> BindParams(ProjectNode node, FlowRunOverrides overrides)
            {
                if (node == null)
                {
                    return OperationResult<MockCustomToolParams>.Fail(OperationFailureKind.ValidationError, "PARAM_NODE_NULL", "待绑定节点不能为空。");
                }

                if (!string.Equals(node.ToolTypeId, MockToolTypeId, StringComparison.Ordinal))
                {
                    return OperationResult<MockCustomToolParams>.Fail(OperationFailureKind.ValidationError, "PARAM_KIND_MISMATCH",
                        "节点 " + node.Name + " 的工具类型不是 " + MockToolTypeId + "。");
                }

                double scale = 1.0;
                JToken scaleToken = node.Parameters == null ? null : node.Parameters["scale"];
                if (scaleToken != null && scaleToken.Type != JTokenType.Null)
                {
                    scale = scaleToken.Value<double>();
                }

                string inputLink = string.Empty;
                JToken inputToken = node.Parameters == null ? null : node.Parameters["input"];
                if (inputToken != null && inputToken.Type != JTokenType.Null)
                {
                    inputLink = inputToken.Value<string>();
                }

                return OperationResult<MockCustomToolParams>.Ok(new MockCustomToolParams(inputLink, scale));
            }
        }

        private sealed class MockCustomToolHandler : IFlowNodeHandler
        {
            private readonly MockCustomToolBinder _binder;
            private int _invocations;

            public MockCustomToolHandler(MockCustomToolBinder binder)
            {
                _binder = binder;
            }

            public string ToolTypeId
            {
                get { return MockToolTypeId; }
            }

            public int Invocations
            {
                get { return Volatile.Read(ref _invocations); }
            }

            public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
            {
                if (request == null)
                {
                    throw new ArgumentNullException(nameof(request));
                }

                if (ct.IsCancellationRequested)
                {
                    return Task.FromResult(OperationResult.Canceled("自定义工具已取消。"));
                }

                OperationResult<MockCustomToolParams> bound = _binder.BindParams(request.Node, request.Overrides);
                if (!bound.IsSuccess)
                {
                    return Task.FromResult(OperationResult.Fail(bound.FailureKind, bound.ErrorCode, bound.Message));
                }

                double inputValue;
                if (!request.DataBus.TryResolveNumber(bound.Value.InputLink, out inputValue))
                {
                    return Task.FromResult(OperationResult.Fail(OperationFailureKind.AlgorithmFailed, "MOCK_INPUT_MISSING",
                        "自定义工具 " + request.NodeName + " 无法解析输入链接 " + bound.Value.InputLink + "。"));
                }

                Interlocked.Increment(ref _invocations);
                request.DataBus.Set<double>(request.NodeName, "Result", inputValue * bound.Value.Scale);
                return Task.FromResult(OperationResult.Ok());
            }
        }

        private sealed class MockEditorFactory : IOperatorEditorFactory
        {
            public string ToolTypeId
            {
                get { return MockToolTypeId; }
            }

            public object CreateEditor(ProjectNode node)
            {
                return new MockEditorSession(node == null ? string.Empty : node.Name);
            }
        }

        private sealed class MockEditorSession
        {
            public MockEditorSession(string nodeName)
            {
                NodeName = nodeName;
            }

            public string NodeName { get; }
        }

        private sealed class MockCustomToolModule : IVisionToolModule
        {
            private readonly MockCustomToolBinder _binder = new MockCustomToolBinder();
            private readonly MockCustomToolHandler _handler;

            public MockCustomToolModule()
            {
                _handler = new MockCustomToolHandler(_binder);
            }

            public string ModuleId
            {
                get { return "sample.mock-custom-tool"; }
            }

            public int HandlerInvocations
            {
                get { return _handler.Invocations; }
            }

            public IEnumerable<VisionToolDescriptor> Tools
            {
                get
                {
                    yield return new VisionToolDescriptor(
                        MockToolTypeId,
                        "示例",
                        "QA 自定义示例",
                        new[] { "mock", "示例工具" },
                        new[] { new PortDescriptor("input", "输入值", ToolPortValueKind.Number) },
                        new[] { new PortDescriptor("Result", "倍增值", ToolPortValueKind.Number) },
                        () => new JObject { ["scale"] = 2.0, ["input"] = string.Empty });
                }
            }

            public IEnumerable<IFlowNodeHandler> Handlers
            {
                get { yield return _handler; }
            }

            public IEnumerable<IToolParameterBinder> ParameterBinders
            {
                get { yield return _binder; }
            }

            public IEnumerable<IOperatorEditorFactory> EditorFactories
            {
                get { yield return new MockEditorFactory(); }
            }
        }

        private sealed class DuplicateMockCustomToolModule : IVisionToolModule
        {
            public string ModuleId
            {
                get { return "sample.mock-custom-tool-duplicate"; }
            }

            public IEnumerable<VisionToolDescriptor> Tools
            {
                get
                {
                    yield return new VisionToolDescriptor(MockToolTypeId, "示例", "重复工具");
                }
            }

            public IEnumerable<IFlowNodeHandler> Handlers
            {
                get { yield break; }
            }

            public IEnumerable<IToolParameterBinder> ParameterBinders
            {
                get { yield break; }
            }

            public IEnumerable<IOperatorEditorFactory> EditorFactories
            {
                get { yield break; }
            }
        }
    }
}
