using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf;
using Veyora.Studio.Wpf.Controls;
using Veyora.Studio.Wpf.Editing.Drop;
using Veyora.Studio.Wpf.Editing.Links;
using Veyora.Studio.Wpf.Editing.Nodes;
using Veyora.Studio.Wpf.Managers;
using Veyora.Studio.Wpf.Services;
using Veyora.Studio.Wpf.ViewModels;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-1c Standards S-02 / S-04 / S-06 最小修复回归：预检异常显式失败（不误报只读）、
    /// 拖入异常转显式拒绝与界面状态一致、文档变更后脏状态不误报未改、右键菜单请求错配与对话框异常兜底、
    /// 非视觉命中父级遍历安全；均为无副作用的内存/离屏验证，不写 C 盘、不修改脚本与测试辅助。
    /// </summary>
    [TestClass]
    public sealed class StudioInputFixRegressionTests
    {
        private const double HostWidth = 800.0;
        private const double HostHeight = 600.0;

        private static DropSurface SurfaceAt(double hostX, double hostY)
        {
            return new DropSurface(hostX, hostY, HostWidth, HostHeight, 0.0, 0.0, 1.0);
        }

        private static IReadOnlyList<VisionToolDescriptor> CreateDescriptors()
        {
            return new[]
            {
                CreateDescriptor(ToolTypeIds.Camera, "图像采集"),
                CreateDescriptor(ToolTypeIds.Matching, "模板匹配"),
                CreateDescriptor(ToolTypeIds.Delay, "延时")
            };
        }

        private static VisionToolDescriptor CreateDescriptor(string toolTypeId, string displayName)
        {
            return new VisionToolDescriptor(
                toolTypeId,
                "测试分类",
                displayName,
                null,
                null,
                null,
                () => new JObject());
        }

        private sealed class FixHarness : IDisposable
        {
            public FixHarness()
            {
                WorkDirectory = StudioTestEnv.CreateTempDirectory("inputfix");
                Descriptors = CreateDescriptors();
                Dialogs = new FakeDialogService();
                Gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(WorkDirectory));
                Vm = new StudioWindowViewModel(Gateway, Dialogs, Descriptors);
                DropService = new ToolNodeCreationService(Descriptors);
            }

            public string WorkDirectory { get; }

            public IReadOnlyList<VisionToolDescriptor> Descriptors { get; }

            public FakeDialogService Dialogs { get; }

            public StudioProjectSessionGateway Gateway { get; }

            public StudioWindowViewModel Vm { get; }

            public ToolNodeCreationService DropService { get; }

            public FlowNodeViewModel DropAndApply(string toolTypeId, double hostX, double hostY)
            {
                ToolDropResult result = DropService.CreateNode(Vm.Session, Vm.SelectedFlow.Flow, toolTypeId, SurfaceAt(hostX, hostY));
                Assert.IsTrue(result.IsCreated, "拖入创建失败：" + result.ErrorCode + " " + result.ErrorMessage);
                Assert.IsTrue(Vm.ApplyDroppedNode(result), "视图模型未接受已创建节点");
                return Vm.SelectedNode;
            }

            public void Dispose()
            {
                Gateway.Dispose();
                StudioTestEnv.DeleteDirectoryQuietly(WorkDirectory);
            }
        }

        private sealed class ThrowingLinkEditService : IStudioLinkEditService
        {
            public Exception Error { get; set; }

            public StudioLinkPrecheckResult Precheck(
                ProjectDocument<JObject> document,
                ProjectFlow<JObject> flow,
                string fromNodeId,
                string toNodeId)
            {
                if (Error != null)
                {
                    throw Error;
                }

                return null;
            }

            public StudioLinkPlan Apply(
                ProjectDocument<JObject> document,
                ProjectFlow<JObject> flow,
                string fromNodeId,
                string toNodeId)
            {
                throw new InvalidOperationException("测试替身不应调用 Apply。");
            }
        }

        private sealed class ThrowingDialogService : IStudioDialogService
        {
            public Exception RenameError { get; set; }

            public List<string> ErrorTitles { get; } = new List<string>();

            public List<string> ErrorMessages { get; } = new List<string>();

            public StudioSaveChangesChoice ConfirmSaveChanges(string projectDisplayName)
            {
                return StudioSaveChangesChoice.Cancel;
            }

            public string ShowOpenProjectDialog(string initialDirectory, string defaultExtension)
            {
                return null;
            }

            public string ShowImportLegacyDialog(string initialDirectory)
            {
                return null;
            }

            public string ShowSaveAsDialog(string suggestedFileName, string initialDirectory, string defaultExtension)
            {
                return null;
            }

            public void ShowError(string title, string message)
            {
                ErrorTitles.Add(title ?? string.Empty);
                ErrorMessages.Add(message ?? string.Empty);
            }

            public string PromptNodeRename(string currentName)
            {
                if (RenameError != null)
                {
                    throw RenameError;
                }

                return null;
            }

            public bool ConfirmLinkOrderChange(string message)
            {
                return false;
            }

            public bool ConfirmNodeDeleteImpact(string message)
            {
                return false;
            }

            public string PromptFlowRename(string currentName)
            {
                return null;
            }

            public bool ConfirmFlowDelete(string flowName, int nodeCount)
            {
                return false;
            }

            public bool ConfirmDiscardEditorDraft(string nodeDisplayName)
            {
                // 默认安全项：继续编辑并保留草稿。
                return false;
            }

            public string ShowOpenImageFileDialog(string initialDirectory)
            {
                return null;
            }

            public string ShowSelectFolderDialog(string initialDirectory)
            {
                return null;
            }

            public bool ShowCameraManager(CameraManagerRequest request, out IReadOnlyList<ProjectCameraConfig> updatedCameras)
            {
                updatedCameras = null;
                return false;
            }

            public bool ShowCommsManager(CommsManagerRequest request, out JObject updatedCommsExtension)
            {
                updatedCommsExtension = null;
                return false;
            }

            public bool ShowVariableManager(VariableManagerRequest request, out VariableTableSnapshot updatedVariables)
            {
                updatedVariables = null;
                return false;
            }
        }

        private static void InjectLinkEditService(StudioWindowViewModel vm, IStudioLinkEditService service)
        {
            FieldInfo field = typeof(StudioWindowViewModel).GetField("_linkEditService", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, "未找到 StudioWindowViewModel._linkEditService 字段");
            field.SetValue(vm, service);
        }

        private static NodeEditMenuItem CreateMenuItem(NodeEditAction action, string label, NodeEditRequest request)
        {
            ConstructorInfo ctor = typeof(NodeEditMenuItem).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(NodeEditAction), typeof(string), typeof(bool), typeof(string), typeof(string), typeof(NodeEditRequest) },
                null);
            Assert.IsNotNull(ctor, "未找到 NodeEditMenuItem 内部构造器");
            return (NodeEditMenuItem)ctor.Invoke(new object[] { action, label, true, string.Empty, string.Empty, request });
        }

        private static ToolNodeDropEventArgs CreateDropCompletedArgs(ToolDropResult result)
        {
            ConstructorInfo ctor = typeof(ToolNodeDropEventArgs).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(ToolDropResult) },
                null);
            Assert.IsNotNull(ctor, "未找到 ToolNodeDropEventArgs 内部构造器");
            return (ToolNodeDropEventArgs)ctor.Invoke(new object[] { result });
        }

        [TestMethod]
        public void PreviewLinkNodes_WhenPrecheckThrows_ReturnsExplicitFailure_NotReadOnlyNull_AndLogsDistinctErrors()
        {
            using (var h = new FixHarness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel from = h.DropAndApply(ToolTypeIds.Camera, 200.0, 120.0);
                FlowNodeViewModel to = h.DropAndApply(ToolTypeIds.Delay, 200.0, 260.0);
                h.Dialogs.SaveAsPaths.Enqueue(Path.Combine(h.WorkDirectory, "inputfix-preview.VY"));
                h.Vm.Save();
                Assert.IsFalse(h.Vm.IsDirty, "前置：保存后基线干净，预检失败不得把未改文档误标脏");
                string beforeDocument = ProjectJson.Write(h.Vm.Session.Document);

                var fake = new ThrowingLinkEditService();
                InjectLinkEditService(h.Vm, fake);
                int logCountBefore = h.Vm.LogHistory.Count;

                fake.Error = new InvalidOperationException("预检数据损坏");
                StudioLinkPrecheckResult first = h.Vm.PreviewLinkNodes(from, to);

                Assert.IsNotNull(first, "预检异常不得返回 null，否则画布会把异常误报成只读/不可编辑");
                Assert.IsFalse(first.CanApply);
                Assert.AreEqual(StudioLinkErrorCodes.PrecheckFailed, first.ErrorCode);
                StringAssert.Contains(first.ErrorMessage, "预检失败");
                StringAssert.Contains(first.ErrorMessage, "预检数据损坏");
                Assert.AreEqual(0, h.Dialogs.ErrorTitles.Count, "悬停预览预检失败不得弹错误对话框");
                StringAssert.Contains(h.Vm.StatusMessage, "预检失败");
                StringAssert.Contains(h.Vm.LogText, "预检数据损坏");
                Assert.AreEqual(logCountBefore + 1, h.Vm.LogHistory.Count, "首次预检失败必须显式写入日志，不得静默吞掉");

                fake.Error = new InvalidOperationException("预检数据损坏");
                StudioLinkPrecheckResult second = h.Vm.PreviewLinkNodes(from, to);
                Assert.IsNotNull(second);
                Assert.AreEqual(StudioLinkErrorCodes.PrecheckFailed, second.ErrorCode);
                Assert.AreEqual(logCountBefore + 1, h.Vm.LogHistory.Count, "相同预检失败在悬停移动中只记录一次，避免刷屏");

                fake.Error = new InvalidDataException("第二次不同故障");
                StudioLinkPrecheckResult third = h.Vm.PreviewLinkNodes(from, to);
                Assert.IsNotNull(third);
                Assert.AreEqual(StudioLinkErrorCodes.PrecheckFailed, third.ErrorCode);
                StringAssert.Contains(third.ErrorMessage, "第二次不同故障");
                Assert.AreEqual(logCountBefore + 2, h.Vm.LogHistory.Count, "失败内容变化后应再次显式记录");

                fake.Error = null;
                StudioLinkPrecheckResult missingResult = h.Vm.PreviewLinkNodes(from, to);
                Assert.IsNotNull(missingResult, "预检服务未返回结果不得伪装成只读/不可编辑的 null");
                Assert.AreEqual(StudioLinkErrorCodes.PrecheckFailed, missingResult.ErrorCode);
                StringAssert.Contains(missingResult.ErrorMessage, "未返回结果");

                Assert.AreEqual(beforeDocument, ProjectJson.Write(h.Vm.Session.Document), "预检失败不得修改文档");
                Assert.IsFalse(h.Vm.IsDirty, "预检失败不得误标脏");
            }
        }

        [TestMethod]
        public void ApplyDroppedNode_CreatedInOtherFlowSameDocument_ReturnsFalseButRefreshesDirty_AndSyncFailureNeverClaimsUnchanged()
        {
            using (var h = new FixHarness())
            {
                h.Vm.NewProject();
                h.Vm.AddFlow();
                Assert.AreEqual(2, h.Vm.Flows.Count);
                StudioFlowTabViewModel firstTab = h.Vm.Flows[0];
                StudioFlowTabViewModel secondTab = h.Vm.SelectedFlow;
                Assert.IsFalse(ReferenceEquals(firstTab, secondTab), "前置：新增流程后应选中第二个流程");
                h.Dialogs.SaveAsPaths.Enqueue(Path.Combine(h.WorkDirectory, "inputfix-dirty.VY"));
                h.Vm.Save();
                Assert.IsFalse(h.Vm.IsDirty, "前置：保存后基线干净");

                ToolDropResult created = h.DropService.CreateNode(h.Vm.Session, firstTab.Flow, ToolTypeIds.Camera, SurfaceAt(220.0, 160.0));
                Assert.IsTrue(created.IsCreated, "前置：拖入创建应成功：" + created.ErrorCode + " " + created.ErrorMessage);
                Assert.IsTrue(h.Gateway.HasUnsavedChanges(h.Vm.Session), "前置：创建服务已真实修改当前会话文档");
                Assert.IsFalse(h.Vm.IsDirty, "前置：画布同步前脏状态尚未刷新");

                bool applied = h.Vm.ApplyDroppedNode(created);

                Assert.IsFalse(applied, "节点属于未选中的流程，不应加入当前画布");
                Assert.IsTrue(h.Vm.IsDirty, "文档已变更时必须刷新脏状态，绝不能误报为未改");
                StringAssert.Contains(h.Vm.WindowTitle, "*");
                Assert.AreEqual(0, secondTab.Nodes.Count);
                Assert.AreEqual(1, firstTab.Flow.Nodes.Count);

                int errorCountBefore = h.Dialogs.ErrorTitles.Count;
                h.Vm.ReportDropSyncFailure(created, new InvalidOperationException("界面绑定故障"));
                StringAssert.Contains(h.Vm.StatusMessage, "节点已创建但界面同步失败");
                StringAssert.Contains(h.Vm.StatusMessage, "界面绑定故障");
                StringAssert.Contains(h.Vm.LogText, ToolDropErrorCodes.UiSyncFailed);
                Assert.IsFalse(h.Vm.StatusMessage.Contains("未能创建节点"), "节点已创建时不得复用拒绝文案伪装成文档未改");
                Assert.AreEqual(errorCountBefore + 1, h.Dialogs.ErrorTitles.Count);
                Assert.AreEqual("节点已创建，但界面同步失败", h.Dialogs.ErrorTitles[h.Dialogs.ErrorTitles.Count - 1]);
                Assert.IsTrue(h.Vm.IsDirty);
            }
        }

        [TestMethod]
        public void ToolDropController_WhenCreateServiceThrowsRecoverable_ConvertsToExplicitRejected_ResetsStateAndRaisesDropRejected()
        {
            var service = new ToolNodeCreationService(new[] { CreateDescriptor(ToolTypeIds.Camera, "图像采集") });
            FieldInfo descriptorsField = typeof(ToolNodeCreationService).GetField("_descriptors", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(descriptorsField, "未找到 ToolNodeCreationService._descriptors 字段");
            var map = (Dictionary<string, VisionToolDescriptor>)descriptorsField.GetValue(service);
            map["BrokenTool"] = null;

            ProjectDocument<JObject> document = ProjectJson.CreateNodeIdentityDocument<JObject>();
            document.Flows.Add(new ProjectFlow<JObject> { Name = "流程1", Nodes = new List<ProjectNode>() });
            var session = new StudioProjectSessionData(document, StudioProjectOrigin.New, null, null, 0);
            var controller = new ToolDropController(service);
            var rejected = new List<ToolNodeDropEventArgs>();
            int canceledCount = 0;
            controller.DropRejected += (sender, e) => rejected.Add(e);
            controller.DragCanceled += (sender, e) => canceledCount++;

            Assert.IsTrue(controller.BeginDrag("BrokenTool", SurfaceAt(100.0, 100.0)));
            controller.Move(SurfaceAt(420.0, 260.0));
            Assert.IsTrue(controller.IsDragging);

            ToolDropResult result = controller.Complete(SurfaceAt(420.0, 260.0), session, document.Flows[0]);

            Assert.IsNotNull(result);
            Assert.IsTrue(result.IsRejected, "创建服务可恢复异常必须转为显式 Rejected，不能穿透界面事件");
            Assert.AreEqual(ToolDropErrorCodes.CreateFailed, result.ErrorCode);
            StringAssert.Contains(result.ErrorMessage, "创建节点失败");
            Assert.AreEqual(1, rejected.Count, "必须触发 DropRejected 以便界面撤回拖拽视觉、释放捕获并提示失败");
            Assert.AreSame(result, rejected[0].Result);
            Assert.AreEqual(0, canceledCount);
            Assert.IsFalse(controller.IsActive, "异常后必须退出拖拽态");
            Assert.IsFalse(controller.IsDragging);
            Assert.IsNull(controller.Complete(SurfaceAt(420.0, 260.0), session, document.Flows[0]), "拖拽态已重置，再次 Complete 应返回 null");
            Assert.AreEqual(0, document.Flows[0].Nodes.Count, "异常不得修改文档");
            Assert.IsNull(document.Extensions);
        }

        [TestMethod]
        public void RequestNodeEdit_WhenRequestTypeMismatched_RejectsExplicitly_WithoutCastExceptionOrMutation()
        {
            using (var h = new FixHarness())
            {
                h.Vm.NewProject();
                FlowNodeViewModel node = h.DropAndApply(ToolTypeIds.Camera, 240.0, 180.0);
                string before = ProjectJson.Write(h.Vm.Session.Document);

                NodeEditMenuItem mismatchedRename = CreateMenuItem(NodeEditAction.Rename, "重命名", new CopyNodeEditRequest(node.NodeId));
                int renameRequestsBefore = h.Dialogs.RenameRequests.Count;
                NodeEditResult renameResult = h.Vm.RequestNodeEdit(node, mismatchedRename);

                Assert.IsNull(renameResult, "动作与请求类型不一致时必须显式拒绝");
                StringAssert.Contains(h.Vm.StatusMessage, "不一致");
                StringAssert.Contains(h.Vm.LogText, NodeEditErrorCodes.UnsupportedRequest);
                Assert.AreEqual(renameRequestsBefore, h.Dialogs.RenameRequests.Count, "请求类型不一致时不应弹出重命名输入框");
                Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "被拒绝的错配请求不得修改文档");

                NodeEditMenuItem mismatchedDelete = CreateMenuItem(NodeEditAction.Delete, "删除", new CopyNodeEditRequest(node.NodeId));
                NodeEditResult deleteResult = h.Vm.RequestNodeEdit(node, mismatchedDelete);

                Assert.IsNull(deleteResult);
                StringAssert.Contains(h.Vm.StatusMessage, "不一致");
                Assert.AreEqual(1, h.Vm.Nodes.Count);
                Assert.AreEqual(before, ProjectJson.Write(h.Vm.Session.Document), "错配的删除请求不得误执行成其他动作");
            }
        }

        [TestMethod]
        public void RequestNodeEdit_WhenRenameDialogThrows_ReportsExplicitFailure_WithoutEscapingOrMutation()
        {
            string workDirectory = StudioTestEnv.CreateTempDirectory("inputfix-dialog");
            try
            {
                var dialogs = new ThrowingDialogService { RenameError = new InvalidOperationException("重命名对话框故障") };
                using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                {
                    IReadOnlyList<VisionToolDescriptor> descriptors = CreateDescriptors();
                    var vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                    var service = new ToolNodeCreationService(descriptors);
                    vm.NewProject();
                    ToolDropResult created = service.CreateNode(vm.Session, vm.SelectedFlow.Flow, ToolTypeIds.Camera, SurfaceAt(240.0, 180.0));
                    Assert.IsTrue(created.IsCreated, created.ErrorCode + " " + created.ErrorMessage);
                    Assert.IsTrue(vm.ApplyDroppedNode(created));
                    FlowNodeViewModel node = vm.SelectedNode;
                    string before = ProjectJson.Write(vm.Session.Document);
                    NodeEditMenu menu = vm.BuildNodeContextMenu(node);
                    Assert.IsNotNull(menu);

                    NodeEditResult result = vm.RequestNodeEdit(node, menu.Find(NodeEditAction.Rename));

                    Assert.IsNull(result, "对话框异常不得穿透右键菜单输入事件");
                    StringAssert.Contains(vm.StatusMessage, "重命名输入失败");
                    StringAssert.Contains(vm.StatusMessage, "重命名对话框故障");
                    StringAssert.Contains(vm.LogText, "重命名对话框故障");
                    Assert.AreEqual(1, dialogs.ErrorTitles.Count);
                    Assert.AreEqual("重命名输入失败", dialogs.ErrorTitles[0]);
                    Assert.AreEqual(before, ProjectJson.Write(vm.Session.Document), "对话框异常不得修改文档");
                    Assert.IsTrue(vm.IsDirty, "此前拖入创建产生的未保存变更不得丢失");
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
            }
        }

        [TestMethod, DoNotParallelize]
        public void MainWindow_OnToolDropCompleted_WhenSyncCannotApply_ReportsSyncFailureAndKeepsDirtyState()
        {
            StudioStaHelper.Run(() =>
            {
                string workDirectory = StudioTestEnv.CreateTempDirectory("inputfix-mainwindow");
                try
                {
                    var dialogs = new FakeDialogService();
                    using (var gateway = new StudioProjectSessionGateway(StudioTestEnv.NewOptions(workDirectory)))
                    {
                        IReadOnlyList<VisionToolDescriptor> descriptors = CreateDescriptors();
                        var vm = new StudioWindowViewModel(gateway, dialogs, descriptors);
                        var service = new ToolNodeCreationService(descriptors);
                        vm.NewProject();
                        vm.AddFlow();
                        dialogs.SaveAsPaths.Enqueue(Path.Combine(workDirectory, "inputfix-mainwindow.VY"));
                        vm.Save();
                        Assert.IsFalse(vm.IsDirty, "前置：保存后基线干净");
                        StudioFlowTabViewModel firstTab = vm.Flows[0];
                        ToolDropResult created = service.CreateNode(vm.Session, firstTab.Flow, ToolTypeIds.Camera, SurfaceAt(240.0, 180.0));
                        Assert.IsTrue(created.IsCreated, created.ErrorCode + " " + created.ErrorMessage);

                        MainWindow window = null;
                        try
                        {
                            window = new MainWindow(vm, service)
                            {
                                WindowStartupLocation = WindowStartupLocation.Manual,
                                Left = -4000,
                                Top = -3000,
                                Width = 1280,
                                Height = 800,
                                ShowInTaskbar = false,
                                ShowActivated = false
                            };
                            window.Show();
                            StudioStaHelper.Pump(window);

                            MethodInfo handler = typeof(MainWindow).GetMethod("OnToolDropCompleted", BindingFlags.Instance | BindingFlags.NonPublic);
                            Assert.IsNotNull(handler, "未找到 MainWindow.OnToolDropCompleted");
                            handler.Invoke(window, new object[] { window, CreateDropCompletedArgs(created) });

                            Assert.IsTrue(vm.IsDirty, "文档已修改时主窗口回调必须刷新脏状态，不能误报未改");
                            StringAssert.Contains(vm.StatusMessage, "节点已创建但界面同步失败");
                            Assert.AreEqual(1, dialogs.ErrorTitles.Count);
                            Assert.AreEqual("节点已创建，但界面同步失败", dialogs.ErrorTitles[0]);
                            Assert.AreEqual(0, vm.Nodes.Count);
                            Assert.AreEqual(1, firstTab.Flow.Nodes.Count);
                        }
                        finally
                        {
                            if (window != null)
                            {
                                dialogs.SaveChoices.Enqueue(StudioSaveChangesChoice.DontSave);
                                window.Close();
                            }
                        }
                    }
                }
                finally
                {
                    StudioTestEnv.DeleteDirectoryQuietly(workDirectory);
                }
            });
        }

        [TestMethod, DoNotParallelize]
        public void FlowCanvasControl_GetParentSafely_HandlesNonVisualHitElement_WithoutThrowing()
        {
            StudioStaHelper.Run(() =>
            {
                MethodInfo method = typeof(FlowCanvasControl).GetMethod("GetParentSafely", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.IsNotNull(method, "未找到 FlowCanvasControl.GetParentSafely");

                var nonVisual = new Run("非视觉命中元素");
                object nonVisualParent = method.Invoke(null, new object[] { nonVisual });
                Assert.IsNull(nonVisualParent, "未挂入逻辑树的非 Visual 内容元素应安全返回 null，而不是触发 VisualTreeHelper.GetParent 异常");

                var border = new Border();
                var child = new Border();
                border.Child = child;
                object visualParent = method.Invoke(null, new object[] { child });
                Assert.AreSame(border, visualParent, "视觉元素仍应沿视觉树返回父级");
            });
        }
    }
}
