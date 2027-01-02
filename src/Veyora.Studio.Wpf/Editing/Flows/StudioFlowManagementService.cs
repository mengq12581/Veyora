using System;
using System.Collections.Generic;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Services;

namespace Veyora.Studio.Wpf.Editing.Flows
{
    /// <summary>
    /// Studio 流程页签管理服务（纯逻辑、零界面依赖）：重命名与删除流程时同步维护
    /// <c>extensions["studio.layout"].flows</c> 流程键，避免布局丢失或遗留孤儿键。
    /// 会话级只读保护、内容级只读保护（未知工具 / 非空工站 / studio.layout 外未知顶层扩展键）、
    /// 非法或冲突名称与唯一流程保护均以稳定错误码显式拒绝；任一步失败均完整回滚流程名、流程列表与扩展字典，
    /// 保证失败时文档零修改。
    /// </summary>
    public sealed class StudioFlowManagementService
    {
        /// <summary>流程名称最大长度（按 Trim 后字符数计）。</summary>
        public const int MaxFlowNameLength = 64;

        /// <summary>Windows 常见非法路径 / 分隔符字符集合（流程名用作布局键与拟文件名，禁止携带）。</summary>
        private const string InvalidNameCharacters = "/\\:*?\"<>|";

        /// <summary>
        /// 重命名流程：先做只读保护、流程归属与名称校验（Trim 后非空、不超过 64 字符、无控制字符与非法字符、
        /// 与工程内其他流程严格唯一且避免仅大小写冲突），与原名完全相同时返回 NoOp（不标脏）。
        /// 同步修改 <see cref="ProjectFlow{T}.Name"/> 并迁移 studio.layout 流程键，任一步失败完整回滚并返回显式失败。
        /// </summary>
        public StudioFlowEditResult RenameFlow(
            StudioProjectSessionData session,
            ProjectFlow<JObject> flow,
            string newName)
        {
            string rawOldName = flow != null ? (flow.Name ?? string.Empty) : string.Empty;
            StudioFlowEditResult blocked = CheckReadOnly(session, rawOldName, string.Empty);
            if (blocked != null)
            {
                return blocked;
            }

            List<ProjectFlow<JObject>> flows = session.Document.Flows;
            if (flow == null || flows == null || !flows.Contains(flow))
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.FlowNotFound,
                    "目标流程不属于当前工程文档，无法重命名。",
                    rawOldName,
                    string.Empty);
            }

            int flowIndex = flows.IndexOf(flow);
            string normalized = newName == null ? string.Empty : newName.Trim();
            string invalidMessage;
            if (!IsValidFlowName(normalized, out invalidMessage))
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.InvalidName,
                    invalidMessage,
                    rawOldName,
                    normalized);
            }

            string oldName = flow.Name ?? string.Empty;
            if (string.Equals(oldName, normalized, StringComparison.Ordinal))
            {
                return StudioFlowEditResult.NoOp(oldName, flowIndex, "流程名称未变化：" + oldName);
            }

            if (HasNameConflict(flows, flow, normalized))
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.DuplicateName,
                    "工程内已存在同名流程：" + normalized,
                    oldName,
                    normalized);
            }

            var snapshot = new DocumentStateSnapshot(session.Document, flow);
            try
            {
                flow.Name = normalized;
                StudioLayoutService.RenameFlowLayout(session.Document, oldName, normalized);
                return StudioFlowEditResult.Success(
                    oldName,
                    normalized,
                    flowIndex,
                    "已将流程「" + oldName + "」重命名为「" + normalized + "」。");
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                snapshot.Restore(ex);
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.LayoutSyncFailed,
                    "流程重命名失败，已回滚原名称与布局：" + ex.Message,
                    oldName,
                    normalized);
            }
        }

        /// <summary>
        /// 删除流程：先做只读保护、流程归属与唯一流程保护（工程至少保留一个流程，否则以
        /// <see cref="StudioFlowEditErrorCodes.CannotDeleteLastFlow"/> 拒绝），确认后从文档移除流程并清理
        /// studio.layout 对应流程键；布局清理失败时完整回滚流程列表与扩展字典。
        /// 成功时返回 <see cref="StudioFlowEditResult.SuggestedSelectedIndex"/> = <c>Math.Max(0, removedIndex - 1)</c>。
        /// </summary>
        public StudioFlowEditResult DeleteFlow(
            StudioProjectSessionData session,
            ProjectFlow<JObject> flow)
        {
            string oldName = flow != null ? (flow.Name ?? string.Empty) : string.Empty;
            StudioFlowEditResult blocked = CheckReadOnly(session, oldName, string.Empty);
            if (blocked != null)
            {
                return blocked;
            }

            List<ProjectFlow<JObject>> flows = session.Document.Flows;
            if (flow == null || flows == null || !flows.Contains(flow))
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.FlowNotFound,
                    "目标流程不属于当前工程文档，无法删除。",
                    oldName,
                    string.Empty);
            }

            if (flows.Count <= 1)
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.CannotDeleteLastFlow,
                    "工程至少保留一个流程，不能删除最后一个流程",
                    oldName,
                    string.Empty);
            }

            int removedIndex = flows.IndexOf(flow);
            int suggestedIndex = Math.Max(0, removedIndex - 1);
            var snapshot = new DocumentStateSnapshot(session.Document, flow);
            try
            {
                flows.RemoveAt(removedIndex);
                StudioLayoutService.RemoveFlowLayout(session.Document, oldName);
                return StudioFlowEditResult.Success(
                    oldName,
                    string.Empty,
                    suggestedIndex,
                    "已删除流程「" + oldName + "」。");
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                snapshot.Restore(ex);
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.LayoutSyncFailed,
                    "流程删除失败，已回滚流程列表与布局：" + ex.Message,
                    oldName,
                    string.Empty);
            }
        }

        /// <summary>会话级与内容级只读保护检查；通过返回 null，否则返回携带稳定错误码的拒绝结果。</summary>
        private static StudioFlowEditResult CheckReadOnly(
            StudioProjectSessionData session,
            string oldFlowName,
            string newFlowName)
        {
            if (session == null)
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.ReadOnlyProtected,
                    "缺少有效工程会话，禁止修改流程。",
                    oldFlowName,
                    newFlowName);
            }

            if (session.IsReadOnlyProtected)
            {
                string reason = string.IsNullOrWhiteSpace(session.ProtectionReason)
                    ? "当前工程处于只读保护，禁止修改流程。"
                    : "当前工程处于只读保护，禁止修改流程：" + session.ProtectionReason;
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.ReadOnlyProtected,
                    reason,
                    oldFlowName,
                    newFlowName);
            }

            string contentReason;
            if (TryDescribeContentProtection(session.Document, out contentReason))
            {
                return StudioFlowEditResult.Failure(
                    StudioFlowEditErrorCodes.ReadOnlyProtected,
                    contentReason,
                    oldFlowName,
                    newFlowName);
            }

            return null;
        }

        /// <summary>
        /// 识别与 Studio 只读保护一致的文档内未识别数据：未内置工具、非空工站数据、
        /// studio.layout 之外的未知顶层扩展键；命中任意一项即只读保护。
        /// </summary>
        private static bool TryDescribeContentProtection(ProjectDocument<JObject> document, out string reason)
        {
            reason = string.Empty;
            if (document == null)
            {
                return false;
            }

            bool hasStationData = false;
            var unknownTools = new List<string>();
            if (document.Flows != null)
            {
                foreach (ProjectFlow<JObject> flow in document.Flows)
                {
                    if (flow == null)
                    {
                        continue;
                    }

                    if (flow.Station != null && flow.Station.HasValues)
                    {
                        hasStationData = true;
                    }

                    if (flow.Nodes == null)
                    {
                        continue;
                    }

                    foreach (ProjectNode node in FlowNodeIdentity.WalkNodes(flow.Nodes))
                    {
                        if (node == null || string.IsNullOrEmpty(node.ToolTypeId))
                        {
                            continue;
                        }

                        if (!IsBuiltInTool(node.ToolTypeId) && !unknownTools.Contains(node.ToolTypeId))
                        {
                            unknownTools.Add(node.ToolTypeId);
                        }
                    }
                }
            }

            var unknownExtensionKeys = new List<string>();
            if (document.Extensions != null)
            {
                foreach (string key in document.Extensions.Keys)
                {
                    if (!string.Equals(key, StudioLayoutService.ExtensionKey, StringComparison.Ordinal))
                    {
                        unknownExtensionKeys.Add(key);
                    }
                }

                unknownExtensionKeys.Sort(StringComparer.Ordinal);
            }

            if (!hasStationData && unknownTools.Count == 0 && unknownExtensionKeys.Count == 0)
            {
                return false;
            }

            var parts = new List<string>();
            if (unknownTools.Count > 0)
            {
                parts.Add("未识别工具：" + string.Join("、", unknownTools));
            }

            if (hasStationData)
            {
                parts.Add("含工站数据");
            }

            if (unknownExtensionKeys.Count > 0)
            {
                parts.Add("未知顶层扩展键：" + string.Join("、", unknownExtensionKeys));
            }

            reason = "工程含 Studio 未识别数据（" + string.Join("；", parts) + "），处于只读保护，禁止修改流程。";
            return true;
        }

        private static bool IsValidFlowName(string normalized, out string message)
        {
            message = string.Empty;
            if (string.IsNullOrEmpty(normalized))
            {
                message = "流程名称不能为空。";
                return false;
            }

            if (normalized.Length > MaxFlowNameLength)
            {
                message = "流程名称长度不能超过 " + MaxFlowNameLength + " 个字符。";
                return false;
            }

            for (int i = 0; i < normalized.Length; i++)
            {
                char ch = normalized[i];
                if (char.IsControl(ch))
                {
                    message = "流程名称不得包含控制字符。";
                    return false;
                }

                if (InvalidNameCharacters.IndexOf(ch) >= 0)
                {
                    message = "流程名称不得包含非法字符（/ \\ : * ? \" < > |）。";
                    return false;
                }
            }

            return true;
        }

        private static bool HasNameConflict(
            List<ProjectFlow<JObject>> flows,
            ProjectFlow<JObject> target,
            string normalized)
        {
            foreach (ProjectFlow<JObject> item in flows)
            {
                if (item == null || ReferenceEquals(item, target))
                {
                    continue;
                }

                string existing = item.Name ?? string.Empty;
                if (string.Equals(existing, normalized, StringComparison.Ordinal)
                    || string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsBuiltInTool(string toolTypeId)
        {
            IReadOnlyList<string> builtIn = ToolTypeIds.BuiltInToolIds;
            for (int i = 0; i < builtIn.Count; i++)
            {
                if (string.Equals(builtIn[i], toolTypeId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 文档变更快照（流程名 + 流程列表 + 扩展字典深克隆）：供重命名/删除在布局同步或清理失败时
        /// 完整回滚，保证“失败不改文档”；回滚自身异常仅附加诊断到主异常 Data，不遮蔽原始失败。
        /// </summary>
        private sealed class DocumentStateSnapshot
        {
            private readonly ProjectDocument<JObject> _document;
            private readonly ProjectFlow<JObject> _flow;
            private readonly string _flowName;
            private readonly List<ProjectFlow<JObject>> _flows;
            private readonly bool _hadExtensions;
            private readonly Dictionary<string, JToken> _extensions;

            internal DocumentStateSnapshot(ProjectDocument<JObject> document, ProjectFlow<JObject> flow)
            {
                _document = document;
                _flow = flow;
                _flowName = flow != null ? flow.Name : null;
                _flows = document.Flows != null ? new List<ProjectFlow<JObject>>(document.Flows) : null;
                _hadExtensions = document.Extensions != null;
                _extensions = document.Extensions != null ? CloneExtensions(document.Extensions) : null;
            }

            internal void Restore(Exception primary)
            {
                try
                {
                    if (_flow != null)
                    {
                        _flow.Name = _flowName;
                    }

                    if (_flows != null && _document.Flows != null)
                    {
                        _document.Flows.Clear();
                        _document.Flows.AddRange(_flows);
                    }

                    _document.Extensions = _hadExtensions ? CloneExtensions(_extensions) : null;
                }
                catch (Exception ex)
                {
                    if (primary != null)
                    {
                        primary.Data["FlowEditRollbackException"] = ex;
                    }
                }
            }

            private static Dictionary<string, JToken> CloneExtensions(Dictionary<string, JToken> source)
            {
                var clone = new Dictionary<string, JToken>(StringComparer.Ordinal);
                if (source != null)
                {
                    foreach (KeyValuePair<string, JToken> pair in source)
                    {
                        clone[pair.Key] = pair.Value == null ? null : pair.Value.DeepClone();
                    }
                }

                return clone;
            }
        }
    }
}
