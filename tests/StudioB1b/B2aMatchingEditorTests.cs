using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;
using Veyora.Studio.Wpf.Editors;
using Veyora.Studio.Wpf.Editors.Matching;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2a 03-matching 定向测试：模板匹配参数编辑器（三中心分栏隔离 TBD-06、三级模板草稿窗与隔离暂存 TBD-07）、
    /// 锁定语义、暂存清理与原子提交、全量校验拦错与首错聚焦、显示配置仅触发重绘回调、历史键原位保留。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2aMatchingEditorTests
    {
        [TestMethod]
        public void Factory_CreatesThreeTabEditor_BasicRunDisplay_WithExpectedTabKeys()
        {
            StudioStaHelper.Run(() =>
            {
                ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                var session = new OperatorEditorSession("流程甲", node);
                var factory = new MatchingOperatorEditorFactory();
                try
                {
                    Assert.AreEqual(ToolTypeIds.Matching, factory.ToolTypeId);

                    var editor = factory.CreateStudioEditor(session.Context);
                    Assert.IsNotNull(editor);
                    Assert.IsInstanceOfType(editor, typeof(MatchingOperatorEditorViewModel));
                    Assert.IsFalse(editor.IsReadOnlyFallback);
                    Assert.AreEqual(ToolTypeIds.Matching, editor.ToolTypeId);

                    IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;
                    Assert.AreEqual(3, tabs.Count);
                    Assert.AreEqual("basic", tabs[0].TabKey);
                    Assert.AreEqual("run", tabs[1].TabKey);
                    Assert.AreEqual("display", tabs[2].TabKey);
                    Assert.AreEqual("基本参数", tabs[0].Title);
                    Assert.AreEqual("运行参数", tabs[1].Title);
                    Assert.AreEqual("结果显示", tabs[2].Title);

                    var basicView = tabs[0].Content as MatchingOperatorEditorView;
                    var runView = tabs[1].Content as MatchingOperatorEditorView;
                    var displayView = tabs[2].Content as MatchingOperatorEditorView;
                    Assert.IsNotNull(basicView);
                    Assert.IsNotNull(runView);
                    Assert.IsNotNull(displayView);
                    Assert.AreEqual("basic", basicView.EditorTabKey);
                    Assert.AreEqual("run", runView.EditorTabKey);
                    Assert.AreEqual("display", displayView.EditorTabKey);
                    Assert.AreSame(editor, basicView.DataContext);

                    // 旧式纯 C# 工厂入口返回受控编辑器对象；工具类型不匹配时返回 null 由宿主降级兜底。
                    object legacyEditor = factory.CreateEditor(node);
                    Assert.IsInstanceOfType(legacyEditor, typeof(MatchingOperatorEditorViewModel));
                    Assert.IsNull(factory.CreateEditor(CreateCameraNode()));
                    Assert.IsNull(factory.CreateStudioEditor(new OperatorEditorContext(
                        "流程甲",
                        "n_0003",
                        "图像采集0",
                        ToolTypeIds.Camera,
                        "图像采集",
                        false,
                        string.Empty,
                        CreateCameraNode(),
                        null,
                        () => { },
                        null)));

                    editor.Dispose();
                }
                finally
                {
                    session.Dispose();
                }
            });
        }

        [TestMethod]
        public void Tbd06_ReferenceCenterPanelA_IsStrictlyIsolatedFromTrialOutputPanelB_AndDisplayConfig()
        {
            ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
            var session = new OperatorEditorSession("流程甲", node);
            var displayCallbacks = new List<JObject>();
            var factory = new MatchingOperatorEditorFactory(onDisplayConfigChanged: config => displayCallbacks.Add(config));
            try
            {
                var editor = (MatchingOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
                session.AttachEditor(editor);

                // 分栏 A 初始摘要只来源于草稿 mModeCoord / mModeCoordLocked。
                Assert.AreEqual(100.5, editor.ReferenceCenterX, 1e-9);
                Assert.AreEqual(200.5, editor.ReferenceCenterY, 1e-9);
                Assert.AreEqual(0.25, editor.ReferenceCenterPhiRad, 1e-9);
                Assert.AreEqual("100.5", editor.ReferenceCenterXText);
                Assert.AreEqual("200.5", editor.ReferenceCenterYText);
                Assert.AreEqual("0.25 rad", editor.ReferenceCenterPhiText);
                Assert.AreEqual("已设置", editor.ReferenceCenterStatusText);
                Assert.AreEqual("未锁定", editor.ReferenceCenterLockText);
                Assert.AreEqual("—", editor.TrialOutputX);
                Assert.AreEqual("尚未试算", editor.TrialOutputStateText);

                // 试算结果只填充分栏 B，绝不可改写分栏 A 或草稿中的 mModeCoord。
                var ports = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["X"] = 999.5,
                    ["Y"] = 888.25,
                    ["Phi"] = 1.25,
                    ["Score"] = 0.987,
                    ["Scale"] = 1.05
                };
                using (var snapshot = new OperatorEditorTrialSnapshot(
                    7,
                    "n_0002",
                    StudioNodeRunState.Ok,
                    12.5,
                    string.Empty,
                    string.Empty,
                    ports,
                    null))
                {
                    editor.OnTrialResultApplied(snapshot);
                }

                Assert.AreEqual(7, editor.LastTrialGenerationId);
                Assert.AreEqual("999.5", editor.TrialOutputX);
                Assert.AreEqual("888.25", editor.TrialOutputY);
                Assert.AreEqual("1.25", editor.TrialOutputPhi);
                Assert.AreEqual("0.987", editor.TrialOutputScore);
                Assert.AreEqual("1.05", editor.TrialOutputScale);
                Assert.AreEqual("试算完成", editor.TrialOutputStateText);

                Assert.AreEqual(100.5, editor.ReferenceCenterX, 1e-9, "分栏 A 参考中心 X 不得被分栏 B 试算输出覆盖");
                Assert.AreEqual(200.5, editor.ReferenceCenterY, 1e-9);
                Assert.AreEqual(0.25, editor.ReferenceCenterPhiRad, 1e-9);
                JObject coordAfterTrial = (JObject)session.DraftNode.Parameters["mModeCoord"];
                Assert.AreEqual(100.5, (double)coordAfterTrial["X"], 1e-9);
                Assert.AreEqual(200.5, (double)coordAfterTrial["Y"], 1e-9);
                Assert.AreEqual(0.25, (double)coordAfterTrial["Phi"], 1e-9);
                Assert.IsTrue((bool)coordAfterTrial["Status"]);

                // 显示配置变更仅触发重绘回调，不触碰分栏 A/B、不跑试算、不写历史。
                Assert.AreEqual(0, displayCallbacks.Count, "加载阶段不得触发显示重绘回调");
                editor.ShowFeaturePoint = false;
                editor.OkColorHex = "#112233";
                editor.LineWidthPx = 2.5;
                Assert.AreEqual(3, displayCallbacks.Count);
                JObject latestOverlay = displayCallbacks[2];
                Assert.IsFalse((bool)latestOverlay["Layers"]["FeaturePoint"]);
                Assert.IsTrue((bool)latestOverlay["Layers"]["SearchRoi"]);
                Assert.AreEqual("#112233", (string)latestOverlay["Style"]["OkColorHex"]);
                Assert.AreEqual(2.5, (double)latestOverlay["Style"]["LineWidthPx"], 1e-9);

                JObject draftOverlay = (JObject)session.DraftNode.Parameters["mDisplayOverlay"];
                Assert.IsFalse((bool)draftOverlay["Layers"]["FeaturePoint"]);
                Assert.AreEqual("#112233", (string)draftOverlay["Style"]["OkColorHex"]);

                Assert.AreEqual(100.5, editor.ReferenceCenterX, 1e-9);
                Assert.AreEqual("999.5", editor.TrialOutputX);
                Assert.AreEqual(7, editor.LastTrialGenerationId);
                Assert.IsFalse(JToken.DeepEquals(coordAfterTrial, new JObject { ["X"] = 1 }), "显示配置变更不得改写 mModeCoord");

                // 非法显示颜色不触发回调，且在校验阶段被拦截（定位到 display 页签 mDisplayOverlay）。
                editor.OkColorHex = "not-a-color";
                Assert.AreEqual(3, displayCallbacks.Count, "非法显示配置不得触发重绘回调");
                OperatorEditorValidationSummary invalidDisplay = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(invalidDisplay.IsValid);
                OperatorEditorValidationIssue displayIssue = invalidDisplay.Issues.FirstOrDefault(issue => issue.FieldKey == "mDisplayOverlay");
                Assert.IsNotNull(displayIssue);
                Assert.AreEqual("display", displayIssue.TabKey);
                Assert.IsFalse(displayIssue.IsWarning);

                // 恢复合法颜色后校验通过。
                editor.OkColorHex = "#4DB07A";
                Assert.AreEqual(4, displayCallbacks.Count);
                Assert.IsTrue(editor.ValidateAndSyncToDraft(session.DraftNode).IsValid);

                editor.Dispose();
            }
            finally
            {
                session.Dispose();
            }
        }

        [TestMethod]
        public void Tbd07_TemplateDraft_Cancel_DeletesStagedFile_LeavesSecondaryDraftAndLiveModelUntouched()
        {
            string root = StudioTestEnv.CreateTempDirectory("b2a-matching-cancel");
            try
            {
                string livePath = WriteLiveModel(root, "models/live.shm", "LIVE-SHM-V1");
                ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                string targetBefore = node.Parameters.ToString(Formatting.None);
                var session = new OperatorEditorSession("流程甲", node);
                var registrations = new List<KeyValuePair<string, string>>();
                var factory = new MatchingOperatorEditorFactory(
                    stagingRootProvider: () => root,
                    subDraftApplier: (apply, pending) => session.ApplySubDraft(apply, pending),
                    registerStagedModel: (staged, target) => registrations.Add(new KeyValuePair<string, string>(staged, target)));
                try
                {
                    var editor = (MatchingOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
                    session.AttachEditor(editor);
                    string draftBefore = session.DraftNode.Parameters.ToString(Formatting.None);

                    MatchingTemplateDraftViewModel draftViewModel = editor.CreateTemplateDraft();
                    Assert.IsNotNull(draftViewModel);
                    Assert.IsTrue(draftViewModel.HasStagedFile, "打开三级窗口必须在隔离暂存目录新建本次暂存模型文件");
                    string stagedPath = draftViewModel.StagedFilePath;
                    Assert.IsTrue(File.Exists(stagedPath), "三级窗口打开后未提交的暂存文件必须真实存在");
                    Assert.IsTrue(
                        stagedPath.StartsWith(Path.Combine(root, ".staging-models") + "\\", StringComparison.OrdinalIgnoreCase),
                        "暂存文件必须落在注入资源根的 .staging-models 下：" + stagedPath);
                    Assert.AreEqual(
                        Convert.ToBase64String(File.ReadAllBytes(livePath)),
                        Convert.ToBase64String(File.ReadAllBytes(stagedPath)),
                        "已有现网模型时暂存工作副本必须从现网模型复制，避免无训练器时损坏模型");

                    // 在三级窗口内修改子草稿字段，尚未确认前不得污染二级草稿与现网 .shm。
                    draftViewModel.Threshold = 45;
                    draftViewModel.TemplateRoiRow2 = 160.0;
                    draftViewModel.ReferenceCenterX = 333.0;
                    draftViewModel.ReferenceCenterY = 444.0;
                    draftViewModel.ReferenceCenterPhiRad = 0.5;
                    draftViewModel.IsReferenceCenterLocked = true;

                    Assert.AreEqual(draftBefore, session.DraftNode.Parameters.ToString(Formatting.None), "三级窗口编辑期不得改写二级草稿");
                    Assert.IsFalse(session.IsDirty);
                    Assert.AreEqual(0, registrations.Count);
                    Assert.AreEqual(0, session.PendingModelInvalidationPaths.Count);

                    draftViewModel.Cancel();

                    Assert.IsTrue(draftViewModel.IsCancelled);
                    Assert.IsFalse(File.Exists(stagedPath), "取消 / X 必须立即删除本次三级窗口新建的暂存 .shm");
                    Assert.AreEqual(draftBefore, session.DraftNode.Parameters.ToString(Formatting.None), "取消后二级草稿零改动");
                    Assert.AreEqual("models/live.shm", session.DraftNode.ModelPath);
                    Assert.AreEqual(targetBefore, node.Parameters.ToString(Formatting.None), "原节点零改动");
                    Assert.AreEqual("models/live.shm", node.ModelPath);
                    Assert.AreEqual("LIVE-SHM-V1", File.ReadAllText(livePath, Encoding.UTF8), "取消后现网 .shm 零改动");
                    Assert.IsFalse(session.IsDirty);
                    Assert.AreEqual(0, registrations.Count);
                    Assert.AreEqual(0, session.PendingModelInvalidationPaths.Count);

                    // 重复取消幂等安全。
                    draftViewModel.Cancel();
                    Assert.IsFalse(File.Exists(stagedPath));

                    editor.Dispose();
                }
                finally
                {
                    session.Dispose();
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(root);
            }
        }

        [TestMethod]
        public void Tbd07_TemplateDraft_Confirm_WritesOnlySecondaryDraft_RegistersPendingPath_DoesNotOverwriteLiveModel()
        {
            string root = StudioTestEnv.CreateTempDirectory("b2a-matching-confirm");
            try
            {
                string livePath = WriteLiveModel(root, "models/live.shm", "LIVE-OLD");
                ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                string targetBefore = node.Parameters.ToString(Formatting.None);
                var session = new OperatorEditorSession("流程甲", node);
                var store = new MatchingTemplateStagingStore(root);
                var registrations = new List<KeyValuePair<string, string>>();
                var editor = new MatchingOperatorEditorViewModel(
                    session.Context,
                    stagingStore: store,
                    subDraftApplier: (apply, pending) => session.ApplySubDraft(apply, pending),
                    registerStagedModel: (staged, target) => registrations.Add(new KeyValuePair<string, string>(staged, target)),
                    stagedModelTrainer: request =>
                    {
                        Assert.AreEqual(40, request.Threshold);
                        Assert.AreEqual("形状模板", request.ModelType);
                        Assert.AreEqual(30.0, request.Row1, 1e-9);
                        Assert.AreEqual(40.0, request.Col1, 1e-9);
                        Assert.AreEqual(100.0, request.Row2, 1e-9);
                        Assert.AreEqual(150.0, request.Col2, 1e-9);
                        Assert.AreEqual(1, request.StarLevels);
                        Assert.AreEqual(2, request.OverLevels);
                        File.WriteAllBytes(request.StagedFilePath, Encoding.UTF8.GetBytes("TRAINED-SHM-" + request.Threshold));
                        return null;
                    });
                session.AttachEditor(editor);
                try
                {
                    MatchingTemplateDraftViewModel draftViewModel = editor.CreateTemplateDraft();
                    Assert.IsNotNull(draftViewModel);
                    string stagedPath = draftViewModel.StagedFilePath;
                    Assert.IsTrue(File.Exists(stagedPath));
                    Assert.AreEqual("模板匹配0Templet", draftViewModel.TemplateRoiName, "沿用既有训练区历史键名 Templet");

                    draftViewModel.ModelType = "形状模板";
                    draftViewModel.Threshold = 40;
                    draftViewModel.StarLevels = 1;
                    draftViewModel.OverLevels = 2;
                    draftViewModel.TemplateRoiRow1 = 30.0;
                    draftViewModel.TemplateRoiCol1 = 40.0;
                    draftViewModel.TemplateRoiRow2 = 100.0;
                    draftViewModel.TemplateRoiCol2 = 150.0;
                    draftViewModel.ReferenceCenterX = 55.5;
                    draftViewModel.ReferenceCenterY = 66.5;
                    draftViewModel.ReferenceCenterPhiRad = 0.125;
                    draftViewModel.ReferenceCenterStatus = true;
                    draftViewModel.IsReferenceCenterLocked = true;

                    Assert.IsTrue(draftViewModel.TryConfirm(), draftViewModel.ValidationMessage);
                    Assert.IsTrue(draftViewModel.IsConfirmed);
                    Assert.IsFalse(draftViewModel.IsCancelled);
                    Assert.AreEqual(string.Empty, draftViewModel.ValidationMessage);

                    // 原节点恒为零改动：三级确定只写二级草稿。
                    Assert.AreEqual(targetBefore, node.Parameters.ToString(Formatting.None), "三级确定不得直接修改主文档原节点");
                    Assert.AreEqual("models/live.shm", node.ModelPath);

                    // 二级草稿已更新全部子草稿字段并保持未展示历史键原位。
                    JObject draftParams = session.DraftNode.Parameters;
                    Assert.AreEqual("形状模板", (string)draftParams["mModelType"]);
                    Assert.AreEqual(40, (int)draftParams["mThreshold"]);
                    Assert.AreEqual(1, (int)draftParams["mStarLevels"]);
                    Assert.AreEqual(2, (int)draftParams["mOverLevels"]);
                    Assert.AreEqual("models/live.shm", session.DraftNode.ModelPath);
                    JObject coord = (JObject)draftParams["mModeCoord"];
                    Assert.AreEqual(55.5, (double)coord["X"], 1e-9);
                    Assert.AreEqual(66.5, (double)coord["Y"], 1e-9);
                    Assert.AreEqual(0.125, (double)coord["Phi"], 1e-9);
                    Assert.IsTrue((bool)coord["Status"]);
                    Assert.IsTrue((bool)draftParams["mModeCoordLocked"]);

                    JObject templateRoi = (JObject)draftParams["mRoiList"]["模板匹配0Templet"];
                    Assert.AreEqual(30.0, (double)templateRoi["row1"], 1e-9);
                    Assert.AreEqual(40.0, (double)templateRoi["col1"], 1e-9);
                    Assert.AreEqual(100.0, (double)templateRoi["row2"], 1e-9);
                    Assert.AreEqual(150.0, (double)templateRoi["col2"], 1e-9);
                    Assert.AreEqual(65.0, (double)templateRoi["midR"], 1e-9);
                    Assert.AreEqual(95.0, (double)templateRoi["midC"], 1e-9);
                    Assert.AreEqual(0, (int)templateRoi["Type"], "既有 ROI 类型字段必须保留");
                    Assert.AreEqual("cyan", (string)templateRoi["Color"], "既有 ROI 颜色字段必须保留");

                    // 搜索区域与未展示历史键原位保留。
                    JObject searchRoi = (JObject)draftParams["mRoiList"]["模板匹配0Search"];
                    Assert.AreEqual(10.0, (double)searchRoi["row1"], 1e-9);
                    Assert.AreEqual(220.0, (double)searchRoi["col2"], 1e-9);
                    Assert.AreEqual("分数", (string)draftParams["mSortType"]);
                    Assert.AreEqual("一致", (string)draftParams["mCompType"]);
                    Assert.AreEqual("正常显示", (string)draftParams["mEditType"]);
                    Assert.AreEqual("手动输入", (string)draftParams["mLinkType"]);
                    Assert.AreEqual("keep-me", (string)draftParams["mCustomLegacyKey"]);

                    // 待失效路径登记与暂存映射登记，但现网 .shm 尚未被覆盖。
                    Assert.AreEqual(1, session.PendingModelInvalidationPaths.Count);
                    Assert.AreEqual("models/live.shm", session.PendingModelInvalidationPaths[0]);
                    Assert.AreEqual(1, registrations.Count);
                    Assert.AreEqual(stagedPath, registrations[0].Key);
                    Assert.AreEqual("models/live.shm", registrations[0].Value);
                    Assert.AreEqual("TRAINED-SHM-40", File.ReadAllText(stagedPath, Encoding.UTF8));
                    Assert.AreEqual("LIVE-OLD", File.ReadAllText(livePath, Encoding.UTF8), "三级确定绝不直接覆盖现网 .shm");
                    Assert.IsTrue(session.IsDirty);

                    // 三级确认后二级编辑器分栏 A 同步刷新为新参考中心与锁定状态。
                    Assert.AreEqual(55.5, editor.ReferenceCenterX, 1e-9);
                    Assert.AreEqual(66.5, editor.ReferenceCenterY, 1e-9);
                    Assert.IsTrue(editor.IsReferenceCenterLockedInDraft);
                    Assert.IsTrue(editor.ReferenceCenterLockText.StartsWith("已锁定", StringComparison.Ordinal));

                    IReadOnlyList<StagedModelMapping> pendingMappings = editor.StagingSession.PendingMappings;
                    Assert.AreEqual(1, pendingMappings.Count);
                    Assert.AreEqual(stagedPath, pendingMappings[0].StagedFilePath);
                    Assert.AreEqual("models/live.shm", pendingMappings[0].TargetRelativeModelPath);

                    // 二级编辑器释放后已交接的待落盘暂存仍保留，供工程保存阶段原子提交并失效缓存。
                    editor.Dispose();
                    Assert.IsTrue(File.Exists(stagedPath), "已交接给工程待保存队列的暂存模型不得随二级编辑器释放被删除");
                    Assert.AreEqual("LIVE-OLD", File.ReadAllText(livePath, Encoding.UTF8));

                    IReadOnlyList<string> committedPaths = store.CommitStagedModels(pendingMappings);
                    Assert.AreEqual(1, committedPaths.Count);
                    Assert.AreEqual(Path.GetFullPath(livePath), committedPaths[0], true);
                    Assert.AreEqual("TRAINED-SHM-40", File.ReadAllText(livePath, Encoding.UTF8));
                }
                finally
                {
                    editor.Dispose();
                    session.Dispose();
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(root);
            }
        }

        [TestMethod]
        public void Tbd07_TemplateDraft_TrainingFailureAndInvalidFields_BlockConfirm_KeepDraftUntouched()
        {
            string root = StudioTestEnv.CreateTempDirectory("b2a-matching-trainfail");
            try
            {
                WriteLiveModel(root, "models/live.shm", "LIVE-OLD");
                ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                var session = new OperatorEditorSession("流程甲", node);
                var store = new MatchingTemplateStagingStore(root);
                bool failTraining = true;
                var editor = new MatchingOperatorEditorViewModel(
                    session.Context,
                    stagingStore: store,
                    subDraftApplier: (apply, pending) => session.ApplySubDraft(apply, pending),
                    stagedModelTrainer: request =>
                    {
                        if (failTraining)
                        {
                            return "训练模板失败：预览图像无有效边缘。";
                        }

                        File.WriteAllBytes(request.StagedFilePath, Encoding.UTF8.GetBytes("OK"));
                        return null;
                    });
                session.AttachEditor(editor);
                try
                {
                    string draftBefore = session.DraftNode.Parameters.ToString(Formatting.None);
                    MatchingTemplateDraftViewModel draftViewModel = editor.CreateTemplateDraft();
                    string stagedPath = draftViewModel.StagedFilePath;

                    // 阈值 < 20 拦错。
                    draftViewModel.Threshold = 19;
                    Assert.IsFalse(draftViewModel.TryConfirm());
                    Assert.IsTrue(draftViewModel.ValidationMessage.Contains("20"));
                    Assert.AreEqual(draftBefore, session.DraftNode.Parameters.ToString(Formatting.None));
                    Assert.IsTrue(File.Exists(stagedPath));

                    // 训练 ROI 非法拦错。
                    draftViewModel.Threshold = 40;
                    draftViewModel.TemplateRoiRow2 = draftViewModel.TemplateRoiRow1;
                    Assert.IsFalse(draftViewModel.TryConfirm());
                    Assert.IsTrue(draftViewModel.ValidationMessage.Contains("row2 > row1"));
                    Assert.AreEqual(draftBefore, session.DraftNode.Parameters.ToString(Formatting.None));

                    // 合法字段但训练器失败：不写二级草稿，保留暂存供取消清理或重试。
                    draftViewModel.TemplateRoiRow2 = 150.0;
                    Assert.IsFalse(draftViewModel.TryConfirm());
                    Assert.IsTrue(draftViewModel.ValidationMessage.StartsWith("训练模板失败", StringComparison.Ordinal));
                    Assert.AreEqual(draftBefore, session.DraftNode.Parameters.ToString(Formatting.None));
                    Assert.IsFalse(session.IsDirty);
                    Assert.IsTrue(File.Exists(stagedPath));

                    draftViewModel.Cancel();
                    Assert.IsFalse(File.Exists(stagedPath), "取消立即删除训练失败的暂存文件");

                    // 重试成功路径：同一编辑器再次打开新三级窗口。
                    failTraining = false;
                    MatchingTemplateDraftViewModel retryViewModel = editor.CreateTemplateDraft();
                    Assert.AreNotSame(draftViewModel, retryViewModel);
                    retryViewModel.Threshold = 35;
                    retryViewModel.TemplateRoiRow1 = 20.0;
                    retryViewModel.TemplateRoiCol1 = 25.0;
                    retryViewModel.TemplateRoiRow2 = 90.0;
                    retryViewModel.TemplateRoiCol2 = 140.0;
                    Assert.IsTrue(retryViewModel.TryConfirm(), retryViewModel.ValidationMessage);
                    Assert.AreEqual(35, (int)session.DraftNode.Parameters["mThreshold"]);
                    Assert.AreEqual("OK", File.ReadAllText(retryViewModel.StagedFilePath, Encoding.UTF8));
                }
                finally
                {
                    editor.Dispose();
                    session.Dispose();
                }
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(root);
            }
        }

        [TestMethod]
        public void Tbd07_LockCheckbox_BlocksReferenceCenterRewrite_WithoutAffectingRuntimeParamsOrOutputs()
        {
            ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
            JObject coord = (JObject)node.Parameters["mModeCoord"];
            coord["X"] = 11.0;
            coord["Y"] = 22.0;
            coord["Phi"] = 0.33;
            var session = new OperatorEditorSession("流程甲", node);
            try
            {
                var editor = new MatchingOperatorEditorViewModel(session.Context);
                session.AttachEditor(editor);
                MatchingTemplateDraftViewModel draftViewModel = editor.CreateTemplateDraft();
                Assert.IsNotNull(draftViewModel);
                Assert.IsFalse(draftViewModel.IsReferenceCenterLocked);

                draftViewModel.IsReferenceCenterLocked = true;
                Assert.IsFalse(draftViewModel.IsReferenceCenterCoordinateEditable);

                // 锁定后：属性写入、拖动/重算写入一律被阻止，坐标保持原值。
                draftViewModel.ReferenceCenterX = 999.0;
                draftViewModel.ReferenceCenterY = 888.0;
                draftViewModel.ReferenceCenterPhiRad = 1.5;
                Assert.AreEqual(11.0, draftViewModel.ReferenceCenterX, 1e-9);
                Assert.AreEqual(22.0, draftViewModel.ReferenceCenterY, 1e-9);
                Assert.AreEqual(0.33, draftViewModel.ReferenceCenterPhiRad, 1e-9);
                Assert.IsFalse(draftViewModel.TryApplyReferenceCenter(500.0, 600.0, 0.9, true));
                Assert.AreEqual(11.0, draftViewModel.ReferenceCenterX, 1e-9);
                Assert.AreEqual(22.0, draftViewModel.ReferenceCenterY, 1e-9);
                Assert.AreEqual(0.33, draftViewModel.ReferenceCenterPhiRad, 1e-9);

                // 锁定不影响运行期匹配：运行参数与分栏 B 试算输出行为完全不受影响。
                editor.MinScore = 0.75;
                var ports = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["X"] = 12.5,
                    ["Y"] = 23.5,
                    ["Phi"] = 0.44,
                    ["Score"] = 0.95,
                    ["Scale"] = 1.0
                };
                using (var snapshot = new OperatorEditorTrialSnapshot(
                    3,
                    "n_0002",
                    StudioNodeRunState.Ok,
                    5.0,
                    string.Empty,
                    string.Empty,
                    ports,
                    null))
                {
                    editor.OnTrialResultApplied(snapshot);
                }

                Assert.AreEqual("12.5", editor.TrialOutputX);
                Assert.AreEqual(11.0, editor.ReferenceCenterX, 1e-9, "锁定状态下的试算输出不得覆盖分栏 A");
                Assert.AreEqual(11.0, (double)session.DraftNode.Parameters["mModeCoord"]["X"], 1e-9);
                Assert.AreEqual(0.75, editor.MinScore, 1e-9);

                // 解锁后允许改写与重算写入；再次锁定保留新值。
                draftViewModel.IsReferenceCenterLocked = false;
                Assert.IsTrue(draftViewModel.IsReferenceCenterCoordinateEditable);
                draftViewModel.ReferenceCenterX = 77.0;
                Assert.AreEqual(77.0, draftViewModel.ReferenceCenterX, 1e-9);
                Assert.IsTrue(draftViewModel.TryApplyReferenceCenter(88.0, 99.0, 0.5, true));
                Assert.AreEqual(88.0, draftViewModel.ReferenceCenterX, 1e-9);
                Assert.AreEqual(99.0, draftViewModel.ReferenceCenterY, 1e-9);
                Assert.AreEqual(0.5, draftViewModel.ReferenceCenterPhiRad, 1e-9);
                Assert.IsTrue(draftViewModel.ReferenceCenterStatus);

                draftViewModel.IsReferenceCenterLocked = true;
                Assert.IsTrue(draftViewModel.TryConfirm(), draftViewModel.ValidationMessage);
                JObject draftCoord = (JObject)session.DraftNode.Parameters["mModeCoord"];
                Assert.AreEqual(88.0, (double)draftCoord["X"], 1e-9);
                Assert.AreEqual(99.0, (double)draftCoord["Y"], 1e-9);
                Assert.AreEqual(0.5, (double)draftCoord["Phi"], 1e-9);
                Assert.IsTrue((bool)draftCoord["Status"]);
                Assert.IsTrue((bool)session.DraftNode.Parameters["mModeCoordLocked"]);
                Assert.AreEqual(0.75, (double)session.DraftNode.Parameters["mMinScore"], 1e-9);

                editor.Dispose();
            }
            finally
            {
                session.Dispose();
            }
        }

        [TestMethod]
        public void StagingStore_SessionCleanup_RegisterMapping_AndAtomicCommit()
        {
            string root = StudioTestEnv.CreateTempDirectory("b2a-matching-store");
            try
            {
                string livePath = WriteLiveModel(root, "models/live.shm", "OLD");
                var store = new MatchingTemplateStagingStore(root);
                Assert.AreEqual(Path.GetFullPath(root), store.ResourceRootDirectory, true);
                Assert.AreEqual(Path.Combine(Path.GetFullPath(root), ".staging-models"), store.StagingDirectory, true);

                using (MatchingTemplateStagingSession session = store.CreateSession())
                {
                    string path1 = session.AllocateStagedFilePath("n_0002");
                    string path2 = session.AllocateStagedFilePath("n_0002");
                    Assert.AreNotEqual(path1, path2);
                    Assert.IsTrue(path1.StartsWith(store.StagingDirectory + "\\", StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(path2.StartsWith(store.StagingDirectory + "\\", StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(path1.EndsWith(".shm", StringComparison.OrdinalIgnoreCase));
                    File.WriteAllBytes(path1, Encoding.UTF8.GetBytes("A"));
                    File.WriteAllBytes(path2, Encoding.UTF8.GetBytes("B"));
                    Assert.AreEqual(2, session.UncommittedStagedFiles.Count);

                    session.DeleteUncommittedStagedFile(path1);
                    Assert.IsFalse(File.Exists(path1));
                    Assert.IsTrue(File.Exists(path2));
                    Assert.AreEqual(1, session.UncommittedStagedFiles.Count);

                    session.DiscardUncommitted();
                    Assert.IsFalse(File.Exists(path2), "丢弃会话必须清理全部未提交暂存文件");
                    Assert.AreEqual(0, session.UncommittedStagedFiles.Count);

                    // 登记映射：同一目标后者替代前者并清理被替代的旧暂存文件。
                    string oldPath = session.AllocateStagedFilePath("n_0002");
                    string newPath = session.AllocateStagedFilePath("n_0002");
                    File.WriteAllBytes(oldPath, Encoding.UTF8.GetBytes("OLD-STAGED"));
                    File.WriteAllBytes(newPath, Encoding.UTF8.GetBytes("NEW-STAGED"));
                    session.RegisterMapping(oldPath, "models/live.shm");
                    Assert.AreEqual(1, session.PendingMappings.Count);
                    session.RegisterMapping(newPath, "models/live.shm");
                    Assert.AreEqual(1, session.PendingMappings.Count);
                    Assert.AreEqual(newPath, session.PendingMappings[0].StagedFilePath);
                    Assert.IsFalse(File.Exists(oldPath), "同一目标重复登记必须清理被替代的旧暂存文件");
                    Assert.AreEqual("OLD", File.ReadAllText(livePath, Encoding.UTF8), "登记映射阶段绝不覆盖现网 .shm");

                    IReadOnlyList<string> committed = store.CommitStagedModels(session.PendingMappings);
                    Assert.AreEqual(1, committed.Count);
                    Assert.AreEqual(Path.GetFullPath(livePath), committed[0], true);
                    Assert.AreEqual("NEW-STAGED", File.ReadAllText(livePath, Encoding.UTF8));
                    Assert.AreEqual(0, Directory.GetFiles(Path.Combine(root, "models"), "*.tmp").Length, "原子提交后不得残留 .tmp");
                    Assert.IsTrue(File.Exists(newPath), "原子提交后暂存文件保留以便重试或上层清理");

                    session.DiscardPendingMappings();
                    Assert.IsFalse(File.Exists(newPath));
                    Assert.AreEqual(0, session.PendingMappings.Count);
                }

                // 目标不存在时原子创建，返回最终绝对路径并去重。
                using (MatchingTemplateStagingSession session = store.CreateSession())
                {
                    string staged = session.AllocateStagedFilePath("n_0003", ".ncm");
                    File.WriteAllBytes(staged, Encoding.UTF8.GetBytes("NCC-DATA"));
                    session.RegisterMapping(staged, "models/sub/new.ncm");
                    IReadOnlyList<string> committed = store.CommitStagedModels(new[]
                    {
                        session.PendingMappings[0],
                        new StagedModelMapping(staged, "models\\sub\\new.ncm")
                    });
                    Assert.AreEqual(1, committed.Count, "重复目标路径必须去重");
                    string expectedFullPath = Path.Combine(root, "models", "sub", "new.ncm");
                    Assert.AreEqual(Path.GetFullPath(expectedFullPath), committed[0], true);
                    Assert.AreEqual("NCC-DATA", File.ReadAllText(expectedFullPath, Encoding.UTF8));
                }

                // 非法映射与越界路径必须被拒绝且不破坏目标文件。
                Assert.AreEqual("NEW-STAGED", File.ReadAllText(livePath, Encoding.UTF8));
                Assert.ThrowsException<FileNotFoundException>(() => store.CommitStagedModels(new[]
                {
                    new StagedModelMapping(Path.Combine(store.StagingDirectory, "missing.shm"), "models/live.shm")
                }));
                Assert.AreEqual("NEW-STAGED", File.ReadAllText(livePath, Encoding.UTF8));
                Assert.ThrowsException<ArgumentException>(() => store.ResolveTargetFullPath("../escape.shm"));
                Assert.ThrowsException<ArgumentException>(() => store.ResolveTargetFullPath("C:/windows/evil.shm"));
                Assert.ThrowsException<ArgumentException>(() => MatchingTemplateStagingStore.NormalizeTargetRelativePath("/rooted.shm"));

                string outsidePath = Path.Combine(root, "outside.shm");
                File.WriteAllBytes(outsidePath, Encoding.UTF8.GetBytes("KEEP"));
                store.DeleteStagedFile(outsidePath);
                Assert.IsTrue(File.Exists(outsidePath), "隔离暂存删除接口不得删除暂存目录之外的文件");
            }
            finally
            {
                StudioTestEnv.DeleteDirectoryQuietly(root);
            }
        }

        [TestMethod]
        public void Validation_BlocksInvalidRanges_FocusesFirstError_AndPreservesHistoricalKeysOnCommit()
        {
            ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
            JObject parameters = node.Parameters;
            parameters["mImages"] = string.Empty;
            parameters["mModelType"] = "未知模板";
            parameters["mThreshold"] = 10;
            parameters["mMinScore"] = 1.5;
            parameters["mMathNumb"] = 0;
            parameters["mMaxOverl"] = -0.2;
            parameters["mGreedDeg"] = 1.5;
            parameters["mStarPhi"] = 30.0;
            parameters["mOverPhi"] = -30.0;
            parameters["mMinScale"] = 0.0;
            parameters["mMaxScale"] = -1.0;
            parameters["mStarLevels"] = -1;
            parameters["mOverLevels"] = -2;
            parameters["mMinLenght"] = -5.0;
            parameters["mSubPixel"] = string.Empty;
            JObject roiList = (JObject)parameters["mRoiList"];
            roiList["模板匹配0Search"] = new JObject
            {
                ["row1"] = 50.0,
                ["col1"] = 60.0,
                ["row2"] = 10.0,
                ["col2"] = 20.0
            };
            parameters["mDisplayOverlay"] = new JObject
            {
                ["Layers"] = new JObject { ["SearchRoi"] = true, ["FeaturePoint"] = true, ["ResultContour"] = true, ["Annotation"] = true },
                ["Style"] = new JObject { ["OkColorHex"] = "bad-color", ["NgColorHex"] = "#E0665C", ["LineWidthPx"] = 0.0, ["FontSizePt"] = 10.0 }
            };
            string targetBefore = parameters.ToString(Formatting.None);

            var session = new OperatorEditorSession("流程甲", node);
            var factory = new MatchingOperatorEditorFactory();
            try
            {
                var editor = (MatchingOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
                session.AttachEditor(editor);

                OperatorEditorValidationSummary invalid = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsFalse(invalid.IsValid);
                Assert.IsNotNull(invalid.FirstError);
                Assert.AreEqual("mImages", invalid.FirstError.FieldKey, "首错必须是 basic 页签的输入图像必填");
                Assert.AreEqual("basic", invalid.FirstError.TabKey);
                Assert.AreEqual("MATCHING_IMAGE_REQUIRED", invalid.FirstError.ErrorCode);

                var fieldsWithErrors = new HashSet<string>(invalid.Issues.Where(i => !i.IsWarning).Select(i => i.FieldKey), StringComparer.Ordinal);
                foreach (string expected in new[]
                {
                    "mImages", "mModelType", "mRoiList", "mThreshold", "mMinScore", "mMathNumb", "mMaxOverl",
                    "mGreedDeg", "mOverPhi", "mMinScale", "mMaxScale", "mStarLevels", "mOverLevels",
                    "mMinLenght", "mSubPixel", "mDisplayOverlay"
                })
                {
                    Assert.IsTrue(fieldsWithErrors.Contains(expected), "缺少字段校验错误：" + expected);
                }

                OperatorEditorValidationSummary tabSummary = new OperatorEditorValidationSummary(invalid.Issues);
                Assert.IsTrue(tabSummary.Issues.Any(i => i.TabKey == "run" && i.FieldKey == "mMinScore"));
                Assert.IsTrue(tabSummary.Issues.Any(i => i.TabKey == "display" && i.FieldKey == "mDisplayOverlay"));

                // 校验失败时「确定」零脏写，原节点保持原样。
                OperatorEditorValidationSummary commitValidation;
                Assert.IsFalse(session.TryCommitToTarget(node, out commitValidation));
                Assert.IsFalse(commitValidation.IsValid);
                Assert.AreEqual(targetBefore, node.Parameters.ToString(Formatting.None), "校验失败必须阻止写回原节点");
                Assert.AreEqual("models/live.shm", node.ModelPath);

                // 修正全部字段：模拟模板窗口把阈值改回合法值后同步提交。
                session.DraftNode.Parameters["mThreshold"] = 30;
                editor.ImageLink = "@图像采集0:Image";
                editor.ModelType = "形状模板";
                editor.SearchRoiRow1 = 10.0;
                editor.SearchRoiCol1 = 20.0;
                editor.SearchRoiRow2 = 110.0;
                editor.SearchRoiCol2 = 220.0;
                editor.MinScore = 0.75;
                editor.MatchCount = 2;
                editor.MaxOverl = 0.4;
                editor.GreedDeg = 0.8;
                editor.StartPhiDeg = -30.0;
                editor.EndPhiDeg = 30.0;
                editor.MinScale = 0.9;
                editor.MaxScale = 1.1;
                editor.StartLevels = 1;
                editor.EndLevels = 2;
                editor.MinLength = 12.5;
                editor.SubPixel = "least_squares";
                editor.OkColorHex = "#D0E0F0";
                editor.NgColorHex = "#E05040";
                editor.LineWidthPx = 2.0;
                editor.FontSizePt = 11.0;

                OperatorEditorValidationSummary valid = editor.ValidateAndSyncToDraft(session.DraftNode);
                Assert.IsTrue(valid.IsValid, "修正后校验必须通过：" + (valid.FirstError != null ? valid.FirstError.Message : string.Empty));
                Assert.IsNull(valid.FirstError);

                Assert.IsTrue(session.TryCommitToTarget(node, out commitValidation));
                Assert.IsTrue(commitValidation.IsValid);

                JObject committed = node.Parameters;
                Assert.AreEqual("@图像采集0:Image", (string)committed["mImages"]);
                Assert.AreEqual("形状模板", (string)committed["mModelType"]);
                Assert.AreEqual(30, (int)committed["mThreshold"]);
                Assert.AreEqual(0.75, (double)committed["mMinScore"], 1e-9);
                Assert.AreEqual(2, (int)committed["mMathNumb"]);
                Assert.AreEqual(0.4, (double)committed["mMaxOverl"], 1e-9);
                Assert.AreEqual(0.8, (double)committed["mGreedDeg"], 1e-9);
                Assert.AreEqual(-30.0, (double)committed["mStarPhi"], 1e-9);
                Assert.AreEqual(30.0, (double)committed["mOverPhi"], 1e-9);
                Assert.AreEqual(0.9, (double)committed["mMinScale"], 1e-9);
                Assert.AreEqual(1.1, (double)committed["mMaxScale"], 1e-9);
                Assert.AreEqual(1, (int)committed["mStarLevels"]);
                Assert.AreEqual(2, (int)committed["mOverLevels"]);
                Assert.AreEqual(12.5, (double)committed["mMinLenght"], 1e-9);
                Assert.AreEqual("least_squares", (string)committed["mSubPixel"]);

                JObject committedSearch = (JObject)committed["mRoiList"]["模板匹配0Search"];
                Assert.AreEqual(10.0, (double)committedSearch["row1"], 1e-9);
                Assert.AreEqual(20.0, (double)committedSearch["col1"], 1e-9);
                Assert.AreEqual(110.0, (double)committedSearch["row2"], 1e-9);
                Assert.AreEqual(220.0, (double)committedSearch["col2"], 1e-9);
                Assert.AreEqual(60.0, (double)committedSearch["midR"], 1e-9);
                Assert.AreEqual(120.0, (double)committedSearch["midC"], 1e-9);

                JObject committedOverlay = (JObject)committed["mDisplayOverlay"];
                Assert.AreEqual("#D0E0F0", (string)committedOverlay["Style"]["OkColorHex"]);
                Assert.AreEqual("#E05040", (string)committedOverlay["Style"]["NgColorHex"]);
                Assert.AreEqual(2.0, (double)committedOverlay["Style"]["LineWidthPx"], 1e-9);
                Assert.AreEqual(11.0, (double)committedOverlay["Style"]["FontSizePt"], 1e-9);

                // 未展示历史键、mModeCoord 与模板训练区域原位保留。
                Assert.AreEqual("分数", (string)committed["mSortType"]);
                Assert.AreEqual("一致", (string)committed["mCompType"]);
                Assert.AreEqual("正常显示", (string)committed["mEditType"]);
                Assert.AreEqual("手动输入", (string)committed["mLinkType"]);
                Assert.AreEqual("数据链接", (string)committed["mLinkRoi"]);
                Assert.AreEqual("0", (string)committed["mStarX"]);
                Assert.AreEqual("0", (string)committed["mStarY"]);
                Assert.AreEqual("100", (string)committed["mEndX"]);
                Assert.AreEqual("100", (string)committed["mEndY"]);
                Assert.AreEqual("keep-me", (string)committed["mCustomLegacyKey"]);
                Assert.AreEqual(100.5, (double)committed["mModeCoord"]["X"], 1e-9);
                Assert.AreEqual(200.5, (double)committed["mModeCoord"]["Y"], 1e-9);
                Assert.AreEqual(0.25, (double)committed["mModeCoord"]["Phi"], 1e-9);
                Assert.IsTrue((bool)committed["mModeCoord"]["Status"]);
                Assert.IsFalse((bool)committed["mModeCoordLocked"]);
                Assert.AreEqual(30.0, (double)committed["mRoiList"]["模板匹配0Templet"]["row1"], 1e-9);
                Assert.AreEqual(140.0, (double)committed["mRoiList"]["模板匹配0Templet"]["col2"], 1e-9);
                Assert.AreEqual("models/live.shm", node.ModelPath);

                editor.Dispose();
            }
            finally
            {
                session.Dispose();
            }
        }

        [TestMethod]
        public void TryFocusField_TabFiltering_AndOffscreenViewsLoadWithoutClipping()
        {
            StudioStaHelper.Run(() =>
            {
                ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                var session = new OperatorEditorSession("流程甲", node);
                var factory = new MatchingOperatorEditorFactory();
                try
                {
                    var editor = (MatchingOperatorEditorViewModel)factory.CreateStudioEditor(session.Context);
                    session.AttachEditor(editor);
                    IReadOnlyList<OperatorEditorTabDescriptor> tabs = editor.Tabs;

                    Assert.IsTrue(editor.TryFocusField("run", "mMinScore"));
                    Assert.AreEqual("mMinScore", editor.LastFocusedFieldKey);
                    var runView = (MatchingOperatorEditorView)tabs[1].Content;
                    Assert.AreEqual("mMinScore", runView.LastFocusedFieldKey);

                    Assert.IsTrue(editor.TryFocusField("basic", "mImages"));
                    Assert.IsTrue(editor.TryFocusField("basic", "mRoiList"));
                    Assert.IsTrue(editor.TryFocusField("basic", "mThreshold"));
                    Assert.IsTrue(editor.TryFocusField("run", "mMinLenght"));
                    Assert.IsTrue(editor.TryFocusField("display", "mDisplayOverlay"));
                    Assert.AreEqual("mDisplayOverlay", editor.LastFocusedFieldKey);
                    Assert.IsFalse(editor.TryFocusField("run", "mMinScoreX"), "未知字段必须返回 false");
                    Assert.IsFalse(editor.TryFocusField("run", "mImages"), "页签过滤：basic 字段不得在 run 页签命中");
                    Assert.IsFalse(editor.TryFocusField("basic", "mDisplayOverlay"), "页签过滤：display 字段不得在 basic 页签命中");

                    // 三个页签视图在真实离屏窗口加载、布局并渲染，关键控件可见且不越界。
                    foreach (OperatorEditorTabDescriptor tab in tabs)
                    {
                        var view = (MatchingOperatorEditorView)tab.Content;
                        Window window = null;
                        try
                        {
                            window = B20VisualTestSurface.ShowOffscreen(view, 800, 600);
                            Assert.IsTrue(view.ActualWidth > 0 && view.ActualHeight > 0);
                            FrameworkElement keyElement = ResolveKeyElement(view, tab.TabKey);
                            Assert.IsNotNull(keyElement, "未找到关键控件：" + tab.Title);
                            B20VisualTestSurface.AssertWithinBounds(keyElement, view, tab.Title + " 关键控件");
                        }
                        finally
                        {
                            if (window != null)
                            {
                                window.Close();
                            }
                        }
                    }

                    editor.Dispose();
                }
                finally
                {
                    session.Dispose();
                }
            });
        }

        [TestMethod]
        public void TemplateDraftWindow_CloseX_CancelsAndDeletesStaged_ConfirmButton_ConfirmsOnlySecondaryDraft()
        {
            StudioStaHelper.Run(() =>
            {
                string root = StudioTestEnv.CreateTempDirectory("b2a-matching-window");
                try
                {
                    string livePath = WriteLiveModel(root, "models/live.shm", "LIVE-OLD");
                    ProjectNode node = CreateMatchingNode("n_0002", "模板匹配0", "models/live.shm");
                    var session = new OperatorEditorSession("流程甲", node);
                    var store = new MatchingTemplateStagingStore(root);
                    var registrations = new List<KeyValuePair<string, string>>();
                    var editor = new MatchingOperatorEditorViewModel(
                        session.Context,
                        stagingStore: store,
                        subDraftApplier: (apply, pending) => session.ApplySubDraft(apply, pending),
                        registerStagedModel: (staged, target) => registrations.Add(new KeyValuePair<string, string>(staged, target)),
                        stagedModelTrainer: request =>
                        {
                            File.WriteAllBytes(request.StagedFilePath, Encoding.UTF8.GetBytes("WINDOW-TRAINED"));
                            return null;
                        });
                    session.AttachEditor(editor);
                    try
                    {
                        // 1) 通过 X / Close 关闭三级窗口：等价取消并删除本次暂存文件。
                        MatchingTemplateDraftViewModel cancelDraft = editor.CreateTemplateDraft();
                        string cancelStaged = cancelDraft.StagedFilePath;
                        var cancelWindow = new MatchingTemplateDraftWindow(cancelDraft)
                        {
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -4000,
                            Top = -3000,
                            ShowActivated = false
                        };
                        cancelWindow.Show();
                        StudioStaHelper.Pump(cancelWindow);
                        cancelWindow.Close();
                        Assert.IsTrue(cancelDraft.IsCancelled);
                        Assert.IsFalse(File.Exists(cancelStaged));
                        Assert.AreEqual("LIVE-OLD", File.ReadAllText(livePath, Encoding.UTF8));
                        Assert.IsFalse(session.IsDirty);

                        // 2) 通过真实确定按钮提交：只写二级草稿 + 登记映射与待失效路径，不覆盖现网 .shm。
                        MatchingTemplateDraftViewModel confirmDraft = editor.CreateTemplateDraft();
                        string confirmStaged = confirmDraft.StagedFilePath;
                        confirmDraft.Threshold = 42;
                        confirmDraft.TemplateRoiRow1 = 15.0;
                        confirmDraft.TemplateRoiCol1 = 16.0;
                        confirmDraft.TemplateRoiRow2 = 95.0;
                        confirmDraft.TemplateRoiCol2 = 96.0;
                        var confirmWindow = new MatchingTemplateDraftWindow(confirmDraft)
                        {
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -4000,
                            Top = -3000,
                            ShowActivated = false
                        };
                        confirmWindow.Show();
                        StudioStaHelper.Pump(confirmWindow);
                        var confirmButton = confirmWindow.FindName("ConfirmButton") as Button;
                        Assert.IsNotNull(confirmButton);
                        B20VisualTestSurface.InvokeButton(confirmButton);
                        StudioStaHelper.Pump(confirmWindow);

                        Assert.IsTrue(confirmDraft.IsConfirmed);
                        Assert.AreEqual(42, (int)session.DraftNode.Parameters["mThreshold"]);
                        Assert.AreEqual(1, session.PendingModelInvalidationPaths.Count);
                        Assert.AreEqual(1, registrations.Count);
                        Assert.AreEqual(confirmStaged, registrations[0].Key);
                        Assert.AreEqual("WINDOW-TRAINED", File.ReadAllText(confirmStaged, Encoding.UTF8));
                        Assert.AreEqual("LIVE-OLD", File.ReadAllText(livePath, Encoding.UTF8));
                        Assert.IsFalse(confirmWindow.IsVisible);
                    }
                    finally
                    {
                        editor.Dispose();
                        session.Dispose();
                    }
                }
                finally
                {
                    StudioTestEnv.DeleteDirectoryQuietly(root);
                }
            });
        }

        private static FrameworkElement ResolveKeyElement(MatchingOperatorEditorView view, string tabKey)
        {
            switch (tabKey)
            {
                case "basic":
                    return view.FindName("ImageLinkBox") as FrameworkElement;
                case "run":
                    return view.FindName("MinScoreBox") as FrameworkElement;
                case "display":
                    return view.FindName("ShowSearchRoiCheckBox") as FrameworkElement;
                default:
                    return null;
            }
        }

        private static string WriteLiveModel(string root, string relativePath, string content)
        {
            string fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            string directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(fullPath, Encoding.UTF8.GetBytes(content));
            return fullPath;
        }

        private static ProjectNode CreateMatchingNode(string id, string name, string modelPath)
        {
            return new ProjectNode
            {
                Id = id,
                ToolTypeId = ToolTypeIds.Matching,
                Name = name,
                ModelPath = modelPath,
                Parameters = new JObject
                {
                    ["mImages"] = "@图像采集0:Image",
                    ["mModelType"] = "形状模板",
                    ["mRoiList"] = new JObject
                    {
                        [name + "Search"] = new JObject
                        {
                            ["Color"] = "cyan",
                            ["Type"] = 0,
                            ["row1"] = 10.0,
                            ["col1"] = 20.0,
                            ["row2"] = 110.0,
                            ["col2"] = 220.0,
                            ["midR"] = 60.0,
                            ["midC"] = 120.0
                        },
                        [name + "Templet"] = new JObject
                        {
                            ["Color"] = "cyan",
                            ["Type"] = 0,
                            ["row1"] = 30.0,
                            ["col1"] = 40.0,
                            ["row2"] = 90.0,
                            ["col2"] = 140.0,
                            ["midR"] = 60.0,
                            ["midC"] = 90.0
                        }
                    },
                    ["mModeCoord"] = new JObject
                    {
                        ["X"] = 100.5,
                        ["Y"] = 200.5,
                        ["Phi"] = 0.25,
                        ["Status"] = true
                    },
                    ["mModeCoordLocked"] = false,
                    ["mMinScore"] = 0.6,
                    ["mMathNumb"] = 1,
                    ["mMaxOverl"] = 0.5,
                    ["mGreedDeg"] = 0.7,
                    ["mStarPhi"] = -12.0,
                    ["mOverPhi"] = 12.0,
                    ["mMinScale"] = 0.8,
                    ["mMaxScale"] = 1.1,
                    ["mStarLevels"] = 0,
                    ["mOverLevels"] = 0,
                    ["mMinLenght"] = 10.0,
                    ["mSubPixel"] = "least_squares",
                    ["mThreshold"] = 30,
                    ["mSortType"] = "分数",
                    ["mCompType"] = "一致",
                    ["mEditType"] = "正常显示",
                    ["mLinkType"] = "手动输入",
                    ["mLinkRoi"] = "数据链接",
                    ["mStarX"] = "0",
                    ["mStarY"] = "0",
                    ["mEndX"] = "100",
                    ["mEndY"] = "100",
                    ["mCustomLegacyKey"] = "keep-me"
                }
            };
        }

        private static ProjectNode CreateCameraNode()
        {
            return new ProjectNode
            {
                Id = "n_0001",
                ToolTypeId = ToolTypeIds.Camera,
                Name = "图像采集0",
                Parameters = new JObject
                {
                    ["mImageSource"] = "指定图像"
                }
            };
        }
    }
}
