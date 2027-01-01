using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;
using Veyora.Platform;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// Studio 工作台视图模型定向测试：工程命令、脏状态提示、取消/失败不丢现场、复开还原布局、
    /// 流程页签、节点选择、只读参数浮窗、空态结果与双区布局比例。
    /// </summary>
    [TestClass]
    public sealed class StudioWorkbenchViewModelTests
    {
        private static readonly Lazy<IReadOnlyList<VisionToolDescriptor>> Catalog =
            new Lazy<IReadOnlyList<VisionToolDescriptor>>(LoadCatalog);

        private static IReadOnlyList<VisionToolDescriptor> LoadCatalog()
        {
            using (var cache = new HalconModelCache())
            {
                return PlatformToolRegistry.Create(null, cache, null).Descriptors;
            }
        }

        private sealed class Harness : IDisposable
        {
            private readonly bool _ownsDirectory;

            public Harness(string workDirectory = null, Func<IStudioProjectGateway, IStudioProjectGateway> wrap = null)
            {
                _ownsDirectory = workDirectory == null;
                WorkDirectory = workDirectory ?? StudioTestEnv.CreateTempDirectory("vm");
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                IStudioProjectGateway exposed = wrap == null ? (IStudioProjectGateway)Gateway : wrap(Gateway);
                Vm = new StudioWindowViewModel(exposed, Dialogs, Catalog.Value);
            }

            public string WorkDirectory { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public StudioWindowViewModel Vm { get; }

            public void Dispose()
            {
                Gateway.Dispose();
                if (_ownsDirectory)
                {
                    StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
                }
            }
        }

        private sealed class SaveRequiresSaveAsOnceGateway : IStudioProjectGateway
        {
            private readonly IStudioProjectGateway _inner;
            private bool _thrown;

            public SaveRequiresSaveAsOnceGateway(IStudioProjectGateway inner)
            {
                _inner = inner;
            }

            public string NativeExtension => _inner.NativeExtension;

            public StudioProjectSessionData CreateNew()
            {
                return _inner.CreateNew();
            }

            public StudioProjectSessionData Open(string path)
            {
                return _inner.Open(path);
            }

            public StudioProjectSessionData ImportLegacyJson(string path)
            {
                return _inner.ImportLegacyJson(path);
            }

            public StudioProjectSessionData Save(StudioProjectSessionData session, string nativePath)
            {
                if (!_thrown)
                {
                    _thrown = true;
                    throw new StudioProjectSaveRequiresSaveAsException("目标不可覆盖，需另存", nativePath);
                }

                return _inner.Save(session, nativePath);
            }

            public bool HasUnsavedChanges(StudioProjectSessionData session)
            {
                return _inner.HasUnsavedChanges(session);
            }
        }

        [TestMethod]
        public void InitialState_IsEmptyWorkbench_WithRealPlatformCatalog_No6418Tool()
        {
            using (var h = new Harness())
            {
                StudioWindowViewModel vm = h.Vm;

                Assert.IsFalse(vm.HasProject);
                Assert.AreEqual("Veyora Vision", vm.BrandName);
                Assert.AreEqual("未打开工程", vm.ProjectChipName);
                Assert.AreEqual("Veyora Vision — 视觉工作台", vm.WindowTitle);
                Assert.IsFalse(vm.IsDirty);
                Assert.IsFalse(vm.CanEdit);
                Assert.IsFalse(vm.SaveCommand.CanExecute(null));
                Assert.IsFalse(vm.SaveAsCommand.CanExecute(null));
                Assert.IsFalse(vm.AddFlowCommand.CanExecute(null));
                Assert.AreEqual(0, vm.Flows.Count);
                Assert.AreEqual(0, vm.Nodes.Count);
                Assert.IsFalse(vm.HasSelectedNode);

                Assert.AreEqual(7, vm.ToolCategories.Count, "首期 7 个内置分类");
                CollectionAssert.AreEqual(
                    new[] { "采集", "定位", "测量", "数据", "区域", "标定", "控制" },
                    vm.ToolCategories.Select(category => category.Name).ToArray());
                Assert.AreEqual(15, vm.ToolCategories.Sum(category => category.Tools.Count), "平台工具目录 15 项内置工具");
                Assert.IsFalse(vm.ToolCategories.SelectMany(category => category.Tools).Any(card => card.ToolTypeId == "ScrewResult"),
                    "Studio 不依赖 6418 域，不得出现 ScrewResult");
                StringAssert.Contains(vm.ToolCountText, "15");
            }
        }

        [TestMethod]
        public void NoSelectedFlow_TwoInstances_DoNotShareNodes_AndKeepReferenceStablePerInstance()
        {
            using (var first = new Harness())
            using (var second = new Harness())
            {
                Assert.IsNull(first.Vm.SelectedFlow, "未打开工程时不应存在选中流程");
                Assert.IsNull(second.Vm.SelectedFlow, "未打开工程时不应存在选中流程");

                ObservableCollection<FlowNodeViewModel> firstNodes = first.Vm.Nodes;
                ObservableCollection<FlowNodeViewModel> secondNodes = second.Vm.Nodes;

                Assert.IsNotNull(firstNodes);
                Assert.IsNotNull(secondNodes);
                Assert.AreEqual(0, firstNodes.Count);
                Assert.AreEqual(0, secondNodes.Count);
                Assert.AreNotSame(firstNodes, secondNodes, "两个无选中流程的工作台实例必须各持独立的空节点集合");
                Assert.AreSame(firstNodes, first.Vm.Nodes, "同一实例重复读取 Nodes 必须返回同一集合引用");
                Assert.AreSame(secondNodes, second.Vm.Nodes, "同一实例重复读取 Nodes 必须返回同一集合引用");

                VisionToolDescriptor camera = Catalog.Value.First(descriptor => descriptor.ToolTypeId == ToolTypes.Camera);
                firstNodes.Add(new FlowNodeViewModel(new ProjectNode { ToolTypeId = ToolTypes.Camera, Name = "隔离探针" }, camera, 0));
                try
                {
                    Assert.AreEqual(1, first.Vm.Nodes.Count, "写入只应影响本实例的空节点集合");
                    Assert.AreEqual(0, second.Vm.Nodes.Count, "向一个实例的空节点集合写入不得污染另一个无选中流程的实例");
                    Assert.AreSame(firstNodes, first.Vm.Nodes, "写入后同一实例仍返回同一集合引用");
                }
                finally
                {
                    firstNodes.Clear();
                }

                Assert.AreEqual(0, first.Vm.Nodes.Count);
                Assert.AreEqual(0, second.Vm.Nodes.Count);
                Assert.AreSame(firstNodes, first.Vm.Nodes);
                Assert.AreSame(secondNodes, second.Vm.Nodes);
            }
        }

        [TestMethod]
        public void NewProject_CreatesCleanV3Project_WithSingleEmptyFlowTab()
        {
            using (var h = new Harness())
            {
                h.Vm.NewProjectCommand.Execute(null);

                Assert.IsTrue(h.Vm.HasProject);
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.IsTrue(h.Vm.CanEdit);
                Assert.IsTrue(h.Vm.SaveCommand.CanExecute(null));
                Assert.AreEqual("未命名工程", h.Vm.ProjectChipName);
                Assert.AreEqual("v3 · 节点 ID", h.Vm.SchemaBadgeText);
                Assert.AreEqual("新建", h.Vm.SourceBadgeText);
                Assert.AreEqual("Veyora Vision — 未命名工程", h.Vm.WindowTitle);
                Assert.AreEqual(1, h.Vm.Flows.Count);
                Assert.AreEqual("流程1", h.Vm.SelectedFlow.Name);
                Assert.AreEqual(0, h.Vm.Nodes.Count);
                Assert.IsTrue(h.Vm.Flows[0].IsSelected);
                Assert.AreEqual(3, h.Vm.Session.Document.SchemaVersion);
                StringAssert.Contains(h.Vm.StatusMessage, "已新建工程");
            }
        }

        [TestMethod]
        public void ImportLegacyV2_MarksDirty_SaveAsCancelKeepsScene_ThenSaveSucceeds()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "通用旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                h.Dialogs.ImportPaths.Enqueue(legacyPath);

                h.Vm.ImportLegacyProjectCommand.Execute(null);

                Assert.IsTrue(h.Vm.HasProject);
                Assert.IsTrue(h.Vm.IsDirty, "旧工程升级到 v3 尚未落盘，必须提示脏状态");
                Assert.AreEqual("通用旧工程.rvproj.json", h.Vm.ProjectChipName);
                Assert.AreEqual("v3 · 节点 ID", h.Vm.SchemaBadgeText);
                Assert.AreEqual("源 v2 → v3", h.Vm.SourceBadgeText);
                Assert.AreEqual(4, h.Vm.Nodes.Count);
                Assert.AreEqual("图像采集0", h.Vm.Nodes[0].Name);
                Assert.AreEqual("n_0001", h.Vm.Nodes[0].NodeId);
                Assert.AreEqual(StudioCanvasMetrics.DefaultNodeX, h.Vm.Nodes[0].X, 1e-9);
                Assert.AreEqual(StudioCanvasMetrics.DefaultNodeY, h.Vm.Nodes[0].Y, 1e-9);
                Assert.AreEqual(StudioCanvasMetrics.DefaultNodeY + StudioCanvasMetrics.DefaultNodeStepY, h.Vm.Nodes[1].Y, 1e-9);
                StringAssert.Contains(h.Vm.WindowTitle, "*");
                StringAssert.Contains(h.Vm.StatusMessage, "已导入旧工程");
                CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "导入不得写出旧工程原件");

                h.Vm.SaveAsCommand.Execute(null);
                Assert.AreEqual(1, h.Dialogs.SaveAsRequests.Count);
                Assert.IsTrue(h.Vm.IsDirty, "取消另存为不得清除脏状态");
                StringAssert.Contains(h.Vm.StatusMessage, "已取消另存为");
                Assert.AreEqual(legacyPath, h.Vm.Session.SourcePath);
                Assert.IsNull(h.Vm.Session.NativePath);
                Assert.AreEqual(4, h.Vm.Nodes.Count, "取消另存为不得丢失现场");

                string vyPath = Path.Combine(h.WorkDirectory, "另存目录", "通用旧工程.VY");
                h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                h.Vm.SaveAsCommand.Execute(null);

                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual(vyPath, h.Vm.Session.NativePath);
                Assert.AreEqual("通用旧工程.VY", h.Vm.ProjectChipName);
                Assert.AreEqual("源 v2 → v3", h.Vm.SourceBadgeText);
                Assert.IsFalse(h.Vm.WindowTitle.EndsWith(" *", StringComparison.Ordinal));
                Assert.IsTrue(File.Exists(vyPath));
                CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath));
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
            }
        }

        [TestMethod]
        public void MoveNode_ViewportAndSave_ReopenInFreshViewModel_RestoresLayoutAndViewport()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("vm-reopen");
            try
            {
                string vyPath = Path.Combine(workDirectory, "布局还原.VY");
                using (var h = new Harness(workDirectory))
                {
                    string legacyPath = FixtureDocuments.WriteV2File(workDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                    h.Dialogs.ImportPaths.Enqueue(legacyPath);
                    h.Vm.ImportLegacyProjectCommand.Execute(null);

                    FlowNodeViewModel node2 = h.Vm.Nodes[1];
                    Assert.IsTrue(h.Vm.MoveNodeTo(node2, 260.5, 88.25));
                    Assert.AreEqual(260.5, node2.X, 1e-9);
                    Assert.AreEqual(88.25, node2.Y, 1e-9);
                    NodeLayoutEntry stored;
                    Assert.IsTrue(StudioLayoutService.TryGetNodeLayout(
                        h.Vm.Session.Document, h.Vm.SelectedFlow.Name, node2.NodeId, out stored));
                    Assert.AreEqual(260.5, stored.X, 1e-9);
                    Assert.AreEqual(88.25, stored.Y, 1e-9);

                    Assert.IsTrue(h.Vm.CommitViewport(14.0, -9.5, 1.25));
                    Assert.AreEqual("125%", h.Vm.ZoomText);
                    ViewportLayoutEntry viewport;
                    Assert.IsTrue(StudioLayoutService.TryGetViewport(h.Vm.Session.Document, h.Vm.SelectedFlow.Name, out viewport));
                    Assert.AreEqual(1.25, viewport.Zoom, 1e-9);

                    h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                    h.Vm.SaveAsCommand.Execute(null);
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.IsTrue(File.Exists(vyPath));
                }

                using (var h = new Harness(workDirectory))
                {
                    h.Dialogs.OpenPaths.Enqueue(vyPath);
                    h.Vm.OpenProjectCommand.Execute(null);

                    Assert.IsTrue(h.Vm.HasProject);
                    Assert.IsFalse(h.Vm.IsDirty);
                    Assert.AreEqual(".VY 单文件", h.Vm.SourceBadgeText);
                    Assert.AreEqual("布局还原.VY", h.Vm.ProjectChipName);
                    Assert.AreEqual(4, h.Vm.Nodes.Count);
                    FlowNodeViewModel node1 = h.Vm.Nodes[0];
                    FlowNodeViewModel node2 = h.Vm.Nodes[1];
                    Assert.AreEqual(StudioCanvasMetrics.DefaultNodeX, node1.X, 1e-9, "未保存布局的节点保持缺省位置");
                    Assert.AreEqual(260.5, node2.X, 1e-9, "复开后必须还原节点布局 X");
                    Assert.AreEqual(88.25, node2.Y, 1e-9, "复开后必须还原节点布局 Y");
                    Assert.AreEqual(1.25, h.Vm.ViewportZoom, 1e-9, "复开后必须还原视口缩放");
                    Assert.AreEqual(14.0, h.Vm.ViewportOffsetX, 1e-9);
                    Assert.AreEqual(-9.5, h.Vm.ViewportOffsetY, 1e-9);
                    Assert.AreEqual("125%", h.Vm.ZoomText);
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void AddFlow_SelectsNewTab_UniqueNames_Dirty_AndSwitchingKeepsPerFlowLayoutAndViewport()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "流程多.VY.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);

                FlowNodeViewModel firstFlowNode = h.Vm.Nodes[0];
                Assert.IsTrue(h.Vm.MoveNodeTo(firstFlowNode, 150.0, 40.0));
                Assert.IsTrue(h.Vm.CommitViewport(5.0, 6.0, 1.1));

                h.Vm.AddFlowCommand.Execute(null);
                Assert.AreEqual(2, h.Vm.Flows.Count);
                Assert.AreEqual("流程2", h.Vm.SelectedFlow.Name);
                Assert.AreEqual(0, h.Vm.Nodes.Count);
                Assert.IsTrue(h.Vm.Flows[1].IsSelected);
                Assert.IsFalse(h.Vm.Flows[0].IsSelected);
                Assert.AreEqual(0.0, h.Vm.ViewportOffsetX, 1e-9, "新流程使用默认视口");
                Assert.AreEqual(1.0, h.Vm.ViewportZoom, 1e-9);
                Assert.IsTrue(h.Vm.IsDirty);

                h.Vm.AddFlowCommand.Execute(null);
                Assert.AreEqual("流程3", h.Vm.SelectedFlow.Name);

                h.Vm.SelectFlowCommand.Execute(h.Vm.Flows[0]);
                Assert.AreEqual("定位流程", h.Vm.SelectedFlow.Name);
                Assert.AreEqual(4, h.Vm.Nodes.Count);
                Assert.AreEqual(150.0, h.Vm.Nodes[0].X, 1e-9, "切回流程后保留该流程已移动节点位置");
                Assert.AreEqual(1.1, h.Vm.ViewportZoom, 1e-9, "切回流程后恢复该流程视口");
                Assert.AreEqual("定位流程", h.Vm.BreadcrumbFlowName);
            }
        }

        [TestMethod]
        public void DirtyPrompt_OpenWithCancelChoice_KeepsSceneAndDoesNotAskForFile()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);
                StudioProjectSessionData sessionBefore = h.Vm.Session;
                h.Vm.SelectNodeCommand.Execute(h.Vm.Nodes[1]);

                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                h.Vm.OpenProjectCommand.Execute(null);

                Assert.AreEqual(1, h.Dialogs.SaveChangesRequests.Count);
                Assert.AreEqual(0, h.Dialogs.OpenDialogRequests, "取消脏状态提示后不得继续打开文件选择器");
                Assert.AreSame(sessionBefore, h.Vm.Session);
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.IsTrue(h.Vm.Nodes[1].IsSelected);
                Assert.AreEqual("n_0002", h.Vm.SelectedNode.NodeId);
                StringAssert.Contains(h.Vm.StatusMessage, "已取消打开工程");
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
            }
        }

        [TestMethod]
        public void OpenOrImportFailure_KeepsCurrentSceneAndSelection_AndReportsError()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);
                h.Vm.SelectNodeCommand.Execute(h.Vm.Nodes[2]);
                FlowNodeViewModel moved = h.Vm.Nodes[1];
                Assert.IsTrue(h.Vm.MoveNodeTo(moved, 333.0, 222.0));
                StudioProjectSessionData sessionBefore = h.Vm.Session;

                string brokenPath = Path.Combine(h.WorkDirectory, "损坏.rvproj.json");
                File.WriteAllText(brokenPath, "{ not json", new System.Text.UTF8Encoding(false));
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                h.Dialogs.ImportPaths.Enqueue(brokenPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);

                Assert.AreEqual(1, h.Dialogs.ErrorTitles.Count);
                StringAssert.Contains(h.Dialogs.ErrorTitles[0], "导入旧工程失败");
                Assert.AreSame(sessionBefore, h.Vm.Session, "失败的导入不得替换当前会话");
                Assert.AreEqual("n_0003", h.Vm.SelectedNode.NodeId);
                Assert.IsTrue(h.Vm.Nodes[2].IsSelected);
                Assert.AreEqual(333.0, moved.X, 1e-9);
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual(4, h.Vm.Nodes.Count);
                StringAssert.Contains(h.Vm.StatusMessage, "导入旧工程失败");

                h.Dialogs.OpenPaths.Enqueue(Path.Combine(h.WorkDirectory, "不存在.VY"));
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                h.Vm.OpenProjectCommand.Execute(null);
                Assert.AreEqual(2, h.Dialogs.ErrorTitles.Count);
                StringAssert.Contains(h.Dialogs.ErrorTitles[1], "打开工程失败");
                Assert.AreSame(sessionBefore, h.Vm.Session);
                Assert.AreEqual("n_0003", h.Vm.SelectedNode.NodeId);
                Assert.IsTrue(h.Vm.IsDirty);
            }
        }

        [TestMethod]
        public void DirtyPromptSaveFailure_AbortsOpen_AndKeepsScene()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);
                StudioProjectSessionData sessionBefore = h.Vm.Session;

                // 脏提示选择“保存”，但另存为给出错误扩展名 → 保存失败 → 必须终止后续打开且保留现场。
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Save);
                h.Dialogs.SaveAsPaths.Enqueue(Path.Combine(h.WorkDirectory, "非法.json"));
                string otherLegacy = FixtureDocuments.WriteV2File(h.WorkDirectory, "另一个.rvproj.json", FixtureDocuments.BuildGenericV2("另一个流程"));
                h.Dialogs.OpenPaths.Enqueue(otherLegacy);
                h.Vm.OpenProjectCommand.Execute(null);

                Assert.AreEqual(1, h.Dialogs.ErrorTitles.Count);
                StringAssert.Contains(h.Dialogs.ErrorTitles[0], "保存工程失败");
                Assert.AreEqual(0, h.Dialogs.OpenDialogRequests, "保存失败后不得继续打开");
                Assert.AreSame(sessionBefore, h.Vm.Session);
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual("定位流程", h.Vm.SelectedFlowName);
                Assert.AreEqual(4, h.Vm.Nodes.Count);
            }
        }

        [TestMethod]
        public void SaveFailure_WhenTargetLocked_KeepsDirtyScene_ThenRetrySucceeds()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);
                string vyPath = Path.Combine(h.WorkDirectory, "锁定目标.VY");
                h.Dialogs.SaveAsPaths.Enqueue(vyPath);
                h.Vm.SaveAsCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsDirty);

                FlowNodeViewModel node = h.Vm.Nodes[0];
                Assert.IsTrue(h.Vm.MoveNodeTo(node, 222.0, 111.0));
                Assert.IsTrue(h.Vm.IsDirty);
                StudioProjectSessionData sessionBefore = h.Vm.Session;

                using (var lockStream = new FileStream(vyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    h.Vm.SaveCommand.Execute(null);
                    Assert.AreEqual(1, h.Dialogs.ErrorTitles.Count);
                    StringAssert.Contains(h.Dialogs.ErrorTitles[0], "保存工程失败");
                    Assert.IsTrue(h.Vm.IsDirty, "保存失败必须保留脏状态");
                    Assert.AreSame(sessionBefore, h.Vm.Session, "保存失败不得替换会话");
                    Assert.AreEqual(222.0, node.X, 1e-9);
                    Assert.AreEqual(vyPath, h.Vm.Session.NativePath);
                }

                h.Vm.SaveCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsDirty, "解除占用后重试保存应清除脏状态");
                Assert.AreEqual(1, h.Dialogs.ErrorTitles.Count);
            }
        }

        [TestMethod]
        public void SaveRequiresSaveAsFromGateway_AutomaticallyPromptsAgain_AndSavesToSecondPath()
        {
            using (var h = new Harness(wrap: inner => new SaveRequiresSaveAsOnceGateway(inner)))
            {
                h.Vm.NewProjectCommand.Execute(null);
                h.Vm.AddFlowCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsDirty);

                string first = Path.Combine(h.WorkDirectory, "第一次.VY");
                string second = Path.Combine(h.WorkDirectory, "第二次.VY");
                h.Dialogs.SaveAsPaths.Enqueue(first);
                h.Dialogs.SaveAsPaths.Enqueue(second);
                h.Vm.SaveAsCommand.Execute(null);

                Assert.AreEqual(2, h.Dialogs.SaveAsRequests.Count, "另存保护异常应自动再次进入另存为");
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual(second, h.Vm.Session.NativePath);
                Assert.IsTrue(File.Exists(second));
                Assert.IsFalse(File.Exists(first));
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
            }
        }

        [TestMethod]
        public void ProtectedLegacyProject_AllowsReadOnlyView_BlocksEditSaveAndAddFlow()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteDomainLegacyV2File(h.WorkDirectory, "含6418数据.rvproj.json");
                byte[] originalBytes = File.ReadAllBytes(legacyPath);
                h.Dialogs.ImportPaths.Enqueue(legacyPath);

                h.Vm.ImportLegacyProjectCommand.Execute(null);

                Assert.IsTrue(h.Vm.HasProject);
                Assert.IsTrue(h.Vm.IsReadOnlyProtected);
                Assert.IsTrue(h.Vm.CanEdit == false);
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("v2 · 旧版只读", h.Vm.SchemaBadgeText);
                Assert.AreEqual("只读保护", h.Vm.SourceBadgeText);
                StringAssert.Contains(h.Vm.ProtectionNotice, "ScrewResult");
                StringAssert.Contains(h.Vm.ProtectionNotice, "禁止");
                Assert.IsFalse(h.Vm.SaveCommand.CanExecute(null));
                Assert.IsFalse(h.Vm.SaveAsCommand.CanExecute(null));
                Assert.IsFalse(h.Vm.AddFlowCommand.CanExecute(null));
                Assert.AreEqual(2, h.Vm.Nodes.Count);
                Assert.IsFalse(h.Vm.Nodes[1].IsKnownTool);
                StringAssert.Contains(h.Vm.Nodes[1].ToolDisplayName, "未识别");
                Assert.AreEqual("旧版无 ID", h.Vm.Nodes[1].NodeIdDisplay);

                // 只读查看：可选择节点、打开参数浮窗、平移缩放界面视口，但不产生文档写入。
                h.Vm.SelectNodeCommand.Execute(h.Vm.Nodes[1]);
                Assert.AreEqual("锁付判定0", h.Vm.SelectedNodeName);
                h.Vm.OpenNodeParametersCommand.Execute(h.Vm.Nodes[1]);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                ParameterRowViewModel datum = h.Vm.ParameterPopupRows.Single(row => row.Key == "datum");
                Assert.AreEqual("图像采集0:Image", datum.ValueText, "未识别工具参数须按原样只读展示");

                FlowNodeViewModel screwNode = h.Vm.Nodes[1];
                double beforeX = screwNode.X;
                double beforeY = screwNode.Y;
                h.Vm.DragNode(screwNode, 400.0, 400.0);
                Assert.AreEqual(beforeX, screwNode.X, 1e-9, "只读保护下禁止拖动节点");
                Assert.AreEqual(beforeY, screwNode.Y, 1e-9, "只读保护下禁止拖动节点");
                Assert.IsFalse(h.Vm.CommitNodePosition(screwNode));
                Assert.IsFalse(h.Vm.CommitViewport(30.0, 30.0, 1.5));
                Assert.IsFalse(h.Vm.Session.Document.Extensions != null && h.Vm.Session.Document.Extensions.ContainsKey(StudioLayoutService.ExtensionKey),
                    "只读保护下禁止写入 studio.layout");

                h.Vm.SaveCommand.Execute(null);
                h.Vm.SaveAsCommand.Execute(null);
                h.Vm.AddFlowCommand.Execute(null);
                Assert.AreEqual(0, h.Dialogs.SaveAsRequests.Count);
                Assert.AreEqual(1, h.Vm.Flows.Count);
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
                Assert.IsTrue(h.Vm.TryClose(), "只读工程关闭不需要保存提示");
                CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(legacyPath), "只读查看全过程不得改动原件");
                Assert.AreEqual(2, h.Vm.Session.Document.SchemaVersion);
            }
        }

        [TestMethod]
        public void ProtectedReal6418Baseline_OpensForReadOnlyView_WithoutReferenceLoss()
        {
            if (!File.Exists(StudioTestEnv.GoldenDemoLegacy))
            {
                Assert.Inconclusive("缺少黄金基线旧工程：" + StudioTestEnv.GoldenDemoLegacy);
            }

            string workDirectory = StudioTestEnv.CreateTempDirectory("vm-real-6418");
            try
            {
                string copyPath = Path.Combine(workDirectory, "6418-demo.rvproj.json");
                File.Copy(StudioTestEnv.GoldenDemoLegacy, copyPath);
                byte[] originalBytes = File.ReadAllBytes(copyPath);
                using (var h = new Harness(workDirectory))
                {
                    h.Dialogs.ImportPaths.Enqueue(copyPath);
                    h.Vm.ImportLegacyProjectCommand.Execute(null);

                    Assert.IsTrue(h.Vm.HasProject);
                    Assert.IsTrue(h.Vm.IsReadOnlyProtected, "未装 6418 扩展时 6418 旧方案仅允许只读查看");
                    Assert.IsFalse(h.Vm.CanEdit);
                    Assert.IsFalse(h.Vm.SaveCommand.CanExecute(null));
                    Assert.IsTrue(h.Vm.Flows.Count >= 1);
                    Assert.IsTrue(h.Vm.Nodes.Count > 0);
                    Assert.IsTrue(h.Vm.Nodes.Any(node => !node.IsKnownTool), "未识别工具节点（如 ScrewResult）应明确标注");
                    Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
                    CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(copyPath), "原件字节不得改变");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod]
        public void Selection_DrivesBreadcrumbAndEmptyResultPanels_NeverShowsSimulatedSuccess()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);

                Assert.IsFalse(h.Vm.HasSelectedNode);
                Assert.IsTrue(h.Vm.IsCurrentResultTab);
                Assert.IsTrue(h.Vm.IsImageTab);
                Assert.AreEqual(0, h.Vm.SelectedNodeOutputRows.Count);

                FlowNodeViewModel measureCircle = h.Vm.Nodes[3];
                h.Vm.SelectNodeCommand.Execute(measureCircle);

                Assert.IsTrue(h.Vm.HasSelectedNode);
                Assert.IsTrue(measureCircle.IsSelected);
                Assert.IsFalse(h.Vm.Nodes[0].IsSelected);
                Assert.AreEqual("测圆0", h.Vm.BreadcrumbNodeName);
                Assert.AreEqual("n_0004", h.Vm.BreadcrumbNodeId);
                Assert.AreEqual("启用", h.Vm.BreadcrumbNodeStatus);
                Assert.AreEqual("测圆", h.Vm.SelectedNodeToolDisplayName);
                Assert.AreEqual("测圆0", h.Vm.SelectedNodeName);
                Assert.AreEqual("n_0004", h.Vm.SelectedNodeIdText);
                Assert.AreEqual(7, h.Vm.SelectedNodeOutputRows.Count, "测圆描述 7 个输出端口");
                Assert.IsTrue(h.Vm.SelectedNodeOutputRows.All(row => !row.HasValue && row.ValueText == "—"),
                    "无真实结果时模块结果/当前结果必须保持空态，不展示模拟成功值");

                h.Vm.ShowModuleResultsTabCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsModuleResultsTab);
                Assert.IsFalse(h.Vm.IsImageTab);
                h.Vm.ShowHistoryResultCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsHistoryResultTab);
                h.Vm.ShowHelpResultCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsHelpResultTab);

                h.Vm.ClearSelectionCommand.Execute(null);
                Assert.IsFalse(h.Vm.HasSelectedNode);
                Assert.IsFalse(measureCircle.IsSelected);
                Assert.AreEqual(0, h.Vm.SelectedNodeOutputRows.Count);
                Assert.AreEqual("未选择节点", h.Vm.SelectedNodeOutputsEmptyText);
            }
        }

        [TestMethod]
        public void ParameterPopup_ShowsRealParametersReadOnly_ClampsPosition_UpdatesAndCloses()
        {
            using (var h = new Harness())
            {
                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);

                FlowNodeViewModel camera = h.Vm.Nodes[0];
                h.Vm.OpenNodeParametersCommand.Execute(camera);

                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.IsTrue(camera.IsSelected, "双击打开参数浮窗时同时选中节点");
                Assert.AreEqual("图像采集0", h.Vm.ParameterPopupTitle);
                Assert.AreEqual("n_0001", h.Vm.ParameterPopupIdText);
                Assert.AreEqual("图像采集", h.Vm.ParameterPopupToolName);
                Assert.IsTrue(h.Vm.HasParameterPopupRows);
                Assert.AreEqual("指定图像", h.Vm.ParameterPopupRows.Single(row => row.Key == "mImageSource").ValueText);
                Assert.AreEqual("images/01.png", h.Vm.ParameterPopupRows.Single(row => row.Key == "mImagePath").ValueText);
                Assert.AreEqual("true", h.Vm.ParameterPopupRows.Single(row => row.Key == "mForRead").ValueText);
                Assert.AreEqual(5, h.Vm.ParameterPopupPortRows.Count, "图像采集 5 个输出端口");
                Assert.IsTrue(h.Vm.ParameterPopupPortRows.All(row => row.ValueText == "—"));

                h.Vm.MoveParameterPopup(-50.0, -20.0, 600.0, 500.0, 340.0, 260.0);
                Assert.AreEqual(4.0, h.Vm.ParameterPopupX, 1e-9);
                Assert.AreEqual(4.0, h.Vm.ParameterPopupY, 1e-9);
                h.Vm.MoveParameterPopup(1000.0, 1000.0, 600.0, 500.0, 340.0, 260.0);
                Assert.AreEqual(600.0 - 340.0 - 4.0, h.Vm.ParameterPopupX, 1e-9);
                Assert.AreEqual(500.0 - 260.0 - 4.0, h.Vm.ParameterPopupY, 1e-9);

                h.Vm.SelectNodeCommand.Execute(h.Vm.Nodes[3]);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual("测圆0", h.Vm.ParameterPopupTitle, "浮窗打开时切换选中节点应同步内容");
                Assert.AreEqual("n_0004", h.Vm.ParameterPopupIdText);

                h.Vm.AddFlowCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsParameterPopupVisible, "切换流程应关闭参数浮窗");

                h.Vm.SelectFlowCommand.Execute(h.Vm.Flows[0]);
                h.Vm.OpenNodeParametersCommand.Execute(h.Vm.Nodes[0]);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                h.Vm.CloseParameterPopupCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual(0, h.Vm.ParameterPopupRows.Count);
            }
        }

        [TestMethod]
        public void LayoutModes_AndSplitRatio_ClampResetRules()
        {
            using (var h = new Harness())
            {
                StudioWindowViewModel vm = h.Vm;
                Assert.AreEqual(StudioLayoutMode.Balanced, vm.LayoutMode);
                Assert.IsTrue(vm.IsBalancedMode);
                Assert.IsFalse(vm.IsDebugMode);
                Assert.AreEqual(0.5, vm.SplitRatio, 1e-9);

                vm.SetDebugLayoutCommand.Execute(null);
                Assert.AreEqual(StudioLayoutMode.Debug, vm.LayoutMode);
                Assert.IsTrue(vm.IsDebugMode);
                Assert.AreEqual(0.36, vm.SplitRatio, 1e-9);

                vm.SetSplitRatio(0.95);
                Assert.AreEqual(StudioCanvasMetrics.MaxSplitRatio, vm.SplitRatio, 1e-9);
                vm.SetSplitRatio(0.05);
                Assert.AreEqual(StudioCanvasMetrics.MinSplitRatio, vm.SplitRatio, 1e-9);
                vm.SetSplitRatio(double.NaN);
                Assert.AreEqual(StudioCanvasMetrics.MinSplitRatio, vm.SplitRatio, 1e-9, "非有限比例必须忽略");
                vm.SetSplitRatio(0.55);
                Assert.AreEqual(0.55, vm.SplitRatio, 1e-9);

                vm.ResetSplitCommand.Execute(null);
                Assert.AreEqual(0.36, vm.SplitRatio, 1e-9, "复位应回到当前模式默认比例");

                vm.SetBalancedLayoutCommand.Execute(null);
                Assert.AreEqual(StudioLayoutMode.Balanced, vm.LayoutMode);
                Assert.AreEqual(0.5, vm.SplitRatio, 1e-9);
            }
        }

        [TestMethod]
        public void TryClose_DirtyPrompt_Choices_KeepOrAllowClose()
        {
            using (var h = new Harness())
            {
                Assert.IsTrue(h.Vm.TryClose(), "无工程可直接关闭");

                string legacyPath = FixtureDocuments.WriteV2File(h.WorkDirectory, "旧工程.rvproj.json", FixtureDocuments.BuildGenericV2());
                h.Dialogs.ImportPaths.Enqueue(legacyPath);
                h.Vm.ImportLegacyProjectCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsDirty);

                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Cancel);
                Assert.IsFalse(h.Vm.TryClose(), "取消关闭必须保持窗口打开");
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual(1, h.Dialogs.SaveChangesRequests.Count);

                // 选择保存但取消另存为：关闭被阻止，且现场不丢。
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Save);
                h.Dialogs.SaveAsPaths.Enqueue(null);
                Assert.IsFalse(h.Vm.TryClose(), "保存取消/失败时不得关闭窗口");
                Assert.IsTrue(h.Vm.IsDirty);
                Assert.AreEqual(legacyPath, h.Vm.Session.SourcePath);

                // 选择保存并成功另存：允许关闭且已落盘。
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.Save);
                h.Dialogs.SaveAsPaths.Enqueue(Path.Combine(h.WorkDirectory, "关闭前保存.VY"));
                Assert.IsTrue(h.Vm.TryClose());
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.IsTrue(File.Exists(Path.Combine(h.WorkDirectory, "关闭前保存.VY")));

                h.Vm.AddFlowCommand.Execute(null);
                Assert.IsTrue(h.Vm.IsDirty);
                h.Dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                Assert.IsTrue(h.Vm.TryClose());
            }
        }

        [TestMethod]
        public void ToolFlyout_OpensCategoryAndCloses()
        {
            using (var h = new Harness())
            {
                ToolCategoryViewModel locate = h.Vm.ToolCategories.Single(category => category.Name == "定位");
                h.Vm.OpenToolFlyoutCommand.Execute(locate);

                Assert.IsTrue(h.Vm.IsToolFlyoutOpen);
                Assert.AreSame(locate, h.Vm.ActiveToolCategory);
                Assert.AreEqual("定位", h.Vm.ActiveToolCategoryTitle);
                Assert.AreEqual(2, locate.Tools.Count);
                Assert.AreEqual("2 项", h.Vm.ActiveToolCategoryCountText);

                h.Vm.CloseToolFlyoutCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsToolFlyoutOpen);
            }
        }

        [TestMethod]
        public void CleanStateSwitchBetweenProjects_NotifiesWindowTitle_AndClosesParameterPopup()
        {
            using (var h = new Harness())
            {
                string vyA = FixtureDocuments.CreateCleanVyFile(h.WorkDirectory, "工程甲.VY", "定位流程");
                string vyB = FixtureDocuments.CreateCleanVyFile(h.WorkDirectory, "工程乙.VY", "乙流程");
                h.Dialogs.OpenPaths.Enqueue(vyA);
                h.Vm.OpenProjectCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("Veyora Vision — 工程甲.VY", h.Vm.WindowTitle);

                h.Vm.OpenNodeParametersCommand.Execute(h.Vm.Nodes[0]);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual("图像采集0", h.Vm.ParameterPopupTitle);

                var changed = new List<string>();
                System.ComponentModel.PropertyChangedEventHandler handler = (sender, e) => changed.Add(e.PropertyName);
                h.Vm.PropertyChanged += handler;
                try
                {
                    h.Dialogs.OpenPaths.Enqueue(vyB);
                    h.Vm.OpenProjectCommand.Execute(null);
                }
                finally
                {
                    h.Vm.PropertyChanged -= handler;
                }

                Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, "干净状态切换不应弹出未保存提示");
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("工程乙.VY", h.Vm.ProjectChipName);
                Assert.AreEqual("Veyora Vision — 工程乙.VY", h.Vm.WindowTitle);
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.WindowTitle), "干净状态切换必须通知窗口标题刷新");
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.IsParameterPopupVisible), "切换工程必须通知参数浮窗关闭");
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.ParameterPopupTitle), "切换工程必须通知参数浮窗内容清空");
                Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                Assert.IsNull(h.Vm.ParameterPopupNode);
                Assert.AreEqual(string.Empty, h.Vm.ParameterPopupTitle);
                Assert.AreEqual(0, h.Vm.ParameterPopupRows.Count);
                Assert.AreEqual(0, h.Vm.ParameterPopupPortRows.Count);
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count);
            }
        }

        [TestMethod]
        public void CleanStateNewProject_WithParameterPopupOpen_NotifiesTitle_AndClosesPopup()
        {
            using (var h = new Harness())
            {
                string vyA = FixtureDocuments.CreateCleanVyFile(h.WorkDirectory, "工程甲.VY", "定位流程");
                h.Dialogs.OpenPaths.Enqueue(vyA);
                h.Vm.OpenProjectCommand.Execute(null);
                Assert.IsFalse(h.Vm.IsDirty);
                h.Vm.OpenNodeParametersCommand.Execute(h.Vm.Nodes[1]);
                Assert.IsTrue(h.Vm.IsParameterPopupVisible);
                Assert.AreEqual("模板匹配0", h.Vm.ParameterPopupTitle);

                var changed = new List<string>();
                System.ComponentModel.PropertyChangedEventHandler handler = (sender, e) => changed.Add(e.PropertyName);
                h.Vm.PropertyChanged += handler;
                try
                {
                    h.Vm.NewProjectCommand.Execute(null);
                }
                finally
                {
                    h.Vm.PropertyChanged -= handler;
                }

                Assert.AreEqual(0, h.Dialogs.SaveChangesRequests.Count, "干净状态新建不应弹出未保存提示");
                Assert.IsFalse(h.Vm.IsDirty);
                Assert.AreEqual("未命名工程", h.Vm.ProjectChipName);
                Assert.AreEqual("Veyora Vision — 未命名工程", h.Vm.WindowTitle);
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.WindowTitle), "干净状态新建必须通知窗口标题刷新");
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.IsParameterPopupVisible), "新建工程必须通知参数浮窗关闭");
                CollectionAssert.Contains(changed, nameof(StudioWindowViewModel.ParameterPopupTitle), "新建工程必须通知参数浮窗内容清空");
                Assert.IsFalse(h.Vm.IsParameterPopupVisible);
                Assert.IsNull(h.Vm.ParameterPopupNode);
                Assert.AreEqual(string.Empty, h.Vm.ParameterPopupTitle);
                Assert.AreEqual(0, h.Vm.ParameterPopupRows.Count);
                Assert.AreEqual(0, h.Vm.ParameterPopupPortRows.Count);
            }
        }
    }
}
