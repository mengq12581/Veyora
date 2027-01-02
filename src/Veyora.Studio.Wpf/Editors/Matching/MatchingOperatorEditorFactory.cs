using System;
using System.Diagnostics;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Halcon;

namespace Veyora.Studio.Wpf.Editors.Matching
{
    /// <summary>
    /// 模板匹配二级参数编辑器工厂（B-2a 03-matching）：
    /// 支持无参默认构造（生产默认行为）与全量委托注入构造（供单测与总装步接线），
    /// 所有可选依赖缺失时优雅降级：无暂存根时三级窗口仅修改参数不落暂存文件；
    /// 无匹配服务/预览帧时三级窗口保留种子暂存文件作为受控暂存占位。
    /// </summary>
    public sealed class MatchingOperatorEditorFactory : IStudioOperatorEditorFactory
    {
        private readonly IMatchingService _matchingService;
        private readonly Func<VisionFrameSnapshot> _previewFrameProvider;
        private readonly Func<string> _stagingRootProvider;
        private readonly Action<Action<ProjectNode>, string> _subDraftApplier;
        private readonly Action<string, string> _registerStagedModel;
        private readonly Action<JObject> _onDisplayConfigChanged;

        /// <summary>
        /// 初始化模板匹配编辑器工厂。
        /// </summary>
        /// <param name="matchingService">可选模板训练/保存服务（供三级模板草稿窗真实训练暂存模型）。</param>
        /// <param name="previewFrameProvider">可选预览帧提供委托（返回独立持有的帧，训练后由编辑器释放）。</param>
        /// <param name="stagingRootProvider">可选资源根提供委托（其下 `.staging-models/` 存放隔离暂存模型）。</param>
        /// <param name="subDraftApplier">可选三级子草稿提交委托（通常绑定到 OperatorEditorSession.ApplySubDraft）。</param>
        /// <param name="registerStagedModel">可选暂存映射登记委托：(stagedFilePath, targetRelativeModelPath)。</param>
        /// <param name="onDisplayConfigChanged">可选显示配置变更回调（仅触发画布重绘，绝不跑算子不写历史）。</param>
        public MatchingOperatorEditorFactory(
            IMatchingService matchingService = null,
            Func<VisionFrameSnapshot> previewFrameProvider = null,
            Func<string> stagingRootProvider = null,
            Action<Action<ProjectNode>, string> subDraftApplier = null,
            Action<string, string> registerStagedModel = null,
            Action<JObject> onDisplayConfigChanged = null)
        {
            _matchingService = matchingService;
            _previewFrameProvider = previewFrameProvider;
            _stagingRootProvider = stagingRootProvider;
            _subDraftApplier = subDraftApplier;
            _registerStagedModel = registerStagedModel;
            _onDisplayConfigChanged = onDisplayConfigChanged;
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return ToolTypeIds.Matching; }
        }

        /// <inheritdoc />
        public object CreateEditor(ProjectNode node)
        {
            if (node == null)
            {
                throw new ArgumentNullException(nameof(node));
            }

            if (!string.Equals(node.ToolTypeId, ToolTypeId, StringComparison.Ordinal))
            {
                return null;
            }

            ProjectNode draftNode = OperatorNodeClone.CloneNode(node);
            var context = new OperatorEditorContext(
                string.Empty,
                FlowNodeIdentity.GetRuntimeKey(node),
                node.Name ?? string.Empty,
                ToolTypeId,
                "模板匹配",
                false,
                string.Empty,
                draftNode,
                null,
                NoOpNotify,
                null);
            return CreateStudioEditor(context);
        }

        /// <inheritdoc />
        public IStudioOperatorEditor CreateStudioEditor(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            if (!string.Equals(context.ToolTypeId, ToolTypeId, StringComparison.Ordinal))
            {
                return null;
            }

            MatchingTemplateStagingStore stagingStore = ResolveStagingStore();
            return new MatchingOperatorEditorViewModel(
                context,
                _matchingService,
                _previewFrameProvider,
                stagingStore,
                _subDraftApplier,
                _registerStagedModel,
                _onDisplayConfigChanged);
        }

        private static void NoOpNotify()
        {
        }

        private MatchingTemplateStagingStore ResolveStagingStore()
        {
            if (_stagingRootProvider == null)
            {
                return null;
            }

            try
            {
                string root = _stagingRootProvider();
                if (string.IsNullOrWhiteSpace(root))
                {
                    return null;
                }

                return new MatchingTemplateStagingStore(root);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                Trace.TraceWarning("解析模板暂存根失败，降级为无暂存模式：{0}", ex.Message);
                return null;
            }
        }

        private static bool IsRecoverable(Exception ex)
        {
            return !(ex is OutOfMemoryException || ex is StackOverflowException || ex is AccessViolationException);
        }
    }
}
