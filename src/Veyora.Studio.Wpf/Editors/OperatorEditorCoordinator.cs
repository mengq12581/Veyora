using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>
    /// 算子编辑器生命周期协调器：
    /// 1. 双击同节点（FlowName + NodeId）复用活跃会话，不覆盖未提交草稿；
    /// 2. 切节点/关闭前先取消在途试算，存在未提交改动时经注入的确认回调询问，拒绝则保留草稿并中止切换；
    /// 3. 只读保护工程强制以只读模式打开（禁止子草稿写入、试算与提交）；
    /// 4. 未注册工厂、工厂返回非 IStudioOperatorEditorFactory、返回 null 或抛出异常时优雅降级只读兜底，绝不崩溃。
    /// 线程规则：本类型与 <see cref="OperatorEditorSession"/> 仅在 UI/STA 线程操作；
    /// 草稿试算在后台线程执行，结果回到 UI 线程后需核对会话与代际号再应用。
    /// </summary>
    public sealed class OperatorEditorCoordinator : IDisposable
    {
        /// <summary>只读保护工程未显式提供原因时的默认说明。</summary>
        public const string DefaultReadOnlyReason = "当前工程处于只读保护，禁止编辑参数。";

        /// <summary>无可视化编辑器降级只读兜底时的原因说明。</summary>
        public const string MissingFactoryReadOnlyReason = "该节点工具未注册可视化编辑器，当前仅支持只读查看。";

        private readonly OperatorEditorFactoryRegistry _factoryRegistry;
        private readonly Dictionary<string, VisionToolDescriptor> _descriptors;
        private readonly OperatorDraftTrialService _trialService;
        private readonly Func<string, bool> _confirmDiscard;
        private readonly Func<string, int, IReadOnlyList<object>> _linkCandidateResolver;

        private OperatorEditorSession _activeSession;
        private OperatorEditorSession _closingSession;
        private int _disposed;

        /// <summary>
        /// 创建编辑器协调器。
        /// </summary>
        /// <param name="factoryRegistry">组合根注册的编辑器工厂注册表（可为 null，等价于未注册任何工厂，全部降级只读兜底）。</param>
        /// <param name="descriptors">平台工具描述目录（用于解析工具显示名与输出端口定义）。</param>
        /// <param name="trialService">可选的独立草稿试算服务；为 null 时不进行试算取消/排空，由协调器在释放时一并释放。</param>
        /// <param name="confirmDiscard">脏草稿丢弃确认回调：参数为节点显示名，返回 true 表示放弃修改并继续，返回 false 表示继续编辑并中止切换/关闭；为 null 时按继续编辑处理，绝不静默丢弃草稿。</param>
        /// <param name="linkCandidateResolver">可选的选源候选解析委托，透传给编辑器上下文。</param>
        public OperatorEditorCoordinator(
            OperatorEditorFactoryRegistry factoryRegistry,
            IEnumerable<VisionToolDescriptor> descriptors = null,
            OperatorDraftTrialService trialService = null,
            Func<string, bool> confirmDiscard = null,
            Func<string, int, IReadOnlyList<object>> linkCandidateResolver = null)
        {
            _factoryRegistry = factoryRegistry;
            _descriptors = new Dictionary<string, VisionToolDescriptor>(StringComparer.Ordinal);
            if (descriptors != null)
            {
                foreach (VisionToolDescriptor descriptor in descriptors)
                {
                    if (descriptor != null && !string.IsNullOrEmpty(descriptor.ToolTypeId))
                    {
                        _descriptors[descriptor.ToolTypeId] = descriptor;
                    }
                }
            }

            _trialService = trialService;
            _confirmDiscard = confirmDiscard;
            _linkCandidateResolver = linkCandidateResolver;
        }

        /// <summary>当前活跃的编辑器会话；未打开时为 null。</summary>
        public OperatorEditorSession ActiveSession
        {
            get { return _activeSession; }
        }

        /// <summary>是否存在活跃的编辑器会话。</summary>
        public bool HasActiveSession
        {
            get { return _activeSession != null; }
        }

        /// <summary>注入的草稿试算服务；未配置时为 null。</summary>
        public OperatorDraftTrialService TrialService
        {
            get { return _trialService; }
        }

        /// <summary>
        /// 打开或复用节点编辑器：
        /// 若目标 (FlowName, NodeId) 与活跃会话一致，直接复用活跃会话（保留未提交草稿与在途试算）；
        /// 否则先走 <see cref="CloseAsync"/> 路径（取消试算、脏草稿确认、排空后丢弃旧会话），
        /// 若用户选择继续编辑则返回 null 并保留原会话。
        /// </summary>
        public async Task<OperatorEditorSession> OpenAsync(
            string flowName,
            ProjectNode targetNode,
            bool projectIsReadOnly = false,
            string readOnlyReason = null)
        {
            ThrowIfDisposed();
            if (targetNode == null)
            {
                throw new ArgumentNullException(nameof(targetNode));
            }

            string normalizedFlowName = flowName ?? string.Empty;
            string nodeId = FlowNodeIdentity.GetRuntimeKey(targetNode);
            OperatorEditorSession current = _activeSession;
            if (current != null
                && string.Equals(current.FlowName, normalizedFlowName, StringComparison.Ordinal)
                && string.Equals(current.NodeId, nodeId, StringComparison.Ordinal))
            {
                return current;
            }

            bool closed = await CloseAsync().ConfigureAwait(true);
            if (!closed)
            {
                return null;
            }

            ThrowIfDisposed();
            OperatorEditorSession session = CreateSession(normalizedFlowName, targetNode, projectIsReadOnly, readOnlyReason);
            _activeSession = session;
            return session;
        }

        /// <summary>
        /// 关闭当前编辑器（亦用于切节点/切流程/切工程前的统一收口）：
        /// 先取消在途试算；若草稿存在未提交改动则调用确认回调，用户选择继续编辑时返回 false 并保留会话；
        /// 确认放弃或无脏改动时进行有界排空并丢弃草稿、释放编辑器，返回 true；
        /// 若试算未能在有界超时内排空则保留活跃会话并返回 false（调用方必须暂缓关闭/切换）。
        /// </summary>
        public async Task<bool> CloseAsync()
        {
            ThrowIfDisposed();
            OperatorEditorSession session = _activeSession;
            OperatorDraftTrialService trialService = _trialService;
            if (trialService != null)
            {
                trialService.RequestCancelCurrent();
            }

            if (session != null && session.IsDirty)
            {
                string displayName = session.Context.NodeName;
                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = session.NodeId;
                }

                bool discard = _confirmDiscard != null && _confirmDiscard(displayName);
                if (!discard)
                {
                    return false;
                }
            }

            if (session != null)
            {
                // 在等待排空之前先标记关闭中：在途试算回调即使抢在排空返回前完成，也会被协调器识别为旧会话结果并丢弃。
                _closingSession = session;
            }

            bool drained = false;
            bool completed = false;
            try
            {
                if (trialService != null)
                {
                    drained = await trialService.CancelAndDrainAsync().ConfigureAwait(true);
                }
                else
                {
                    drained = true;
                }

                completed = true;
            }
            finally
            {
                if (completed && drained)
                {
                    if (session != null)
                    {
                        if (ReferenceEquals(_activeSession, session))
                        {
                            _activeSession = null;
                        }

                        if (ReferenceEquals(_closingSession, session))
                        {
                            _closingSession = null;
                        }

                        session.Discard();
                    }
                }
                else if (session != null && ReferenceEquals(_closingSession, session))
                {
                    // 排空超时或排空异常：保留活跃会话并撤销“关闭中”标记，绝不丢弃仍在使用的会话。
                    _closingSession = null;
                }
            }

            return drained;
        }

        /// <summary>
        /// 使用当前活跃会话的草稿对前缀克隆流发起后台试算；只读会话或未配置试算服务时显式拒绝。
        /// 返回的快照若在回到调用方前已过期（会话已切换/关闭或代际号落后）会当场释放并返回 null。
        /// </summary>
        public async Task<OperatorEditorTrialSnapshot> RunActiveDraftTrialAsync(
            ProjectFlow<JObject> sourceFlow,
            StudioDebugRunOptions options,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            OperatorEditorSession session = _activeSession;
            if (session == null)
            {
                throw new InvalidOperationException("当前没有打开的算子编辑器会话，无法发起草稿试算。");
            }

            if (session.IsReadOnly)
            {
                throw new InvalidOperationException("当前编辑器处于只读模式，禁止执行草稿试算：" + session.ReadOnlyReason);
            }

            OperatorDraftTrialService trialService = _trialService;
            if (trialService == null)
            {
                throw new InvalidOperationException("未配置草稿试算服务，无法发起草稿试算。");
            }

            OperatorEditorTrialSnapshot snapshot = await trialService
                .RunDraftTrialAsync(sourceFlow, session.NodeId, session.DraftNode, options, cancellationToken)
                .ConfigureAwait(true);
            if (snapshot == null)
            {
                return null;
            }

            if (!ReferenceEquals(_activeSession, session)
                || ReferenceEquals(_closingSession, session)
                || snapshot.GenerationId != trialService.CurrentGenerationId
                || Volatile.Read(ref _disposed) != 0)
            {
                snapshot.Dispose();
                return null;
            }

            return snapshot;
        }

        /// <summary>
        /// 释放协调器：强制丢弃活跃会话（不再询问）并释放试算服务；重复调用幂等安全。
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            OperatorEditorSession session = _activeSession;
            _activeSession = null;
            try
            {
                if (session != null)
                {
                    session.Discard();
                }
            }
            finally
            {
                if (_trialService != null)
                {
                    _trialService.Dispose();
                }
            }
        }

        private OperatorEditorSession CreateSession(
            string flowName,
            ProjectNode targetNode,
            bool projectIsReadOnly,
            string readOnlyReason)
        {
            string toolTypeId = targetNode.ToolTypeId ?? string.Empty;
            VisionToolDescriptor descriptor = null;
            if (toolTypeId.Length > 0)
            {
                _descriptors.TryGetValue(toolTypeId, out descriptor);
            }

            string effectiveReason = projectIsReadOnly
                ? (string.IsNullOrWhiteSpace(readOnlyReason) ? DefaultReadOnlyReason : readOnlyReason)
                : null;

            var session = new OperatorEditorSession(
                flowName,
                targetNode,
                projectIsReadOnly,
                effectiveReason,
                descriptor,
                _linkCandidateResolver);

            IStudioOperatorEditorFactory studioFactory = ResolveStudioFactory(toolTypeId);
            IStudioOperatorEditor editor = TryCreateFactoryEditor(studioFactory, session.Context);
            if (editor == null)
            {
                if (!session.IsReadOnly)
                {
                    session.MarkReadOnlyFallback(MissingFactoryReadOnlyReason);
                }

                // MarkReadOnlyFallback 已同步更新会话上下文只读标记，兜底编辑器直接使用会话上下文。
                editor = new ReadOnlyFallbackOperatorEditor(session.Context);
            }

            session.AttachEditor(editor);
            return session;
        }

        private IStudioOperatorEditorFactory ResolveStudioFactory(string toolTypeId)
        {
            if (_factoryRegistry == null || string.IsNullOrEmpty(toolTypeId))
            {
                return null;
            }

            IOperatorEditorFactory factory;
            if (!_factoryRegistry.TryGetFactory(toolTypeId, out factory) || factory == null)
            {
                return null;
            }

            // 仅实现纯 C# IOperatorEditorFactory 的工厂或类型不符实例均按无工厂处理并降级只读兜底。
            return factory as IStudioOperatorEditorFactory;
        }

        private static IStudioOperatorEditor TryCreateFactoryEditor(
            IStudioOperatorEditorFactory factory,
            OperatorEditorContext context)
        {
            if (factory == null)
            {
                return null;
            }

            try
            {
                return factory.CreateStudioEditor(context);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("创建算子参数编辑器失败，已降级为只读兜底：{0}", ex.Message);
                return null;
            }
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(OperatorEditorCoordinator));
            }
        }
    }
}
