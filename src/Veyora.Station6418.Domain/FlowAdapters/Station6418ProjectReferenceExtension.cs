using System;
using System.Collections.Generic;

using Veyora.Flow;

namespace Veyora.Station6418.Domain.FlowAdapters
{
    /// <summary>
    /// 6418 工站专用引用迁移扩展：<see cref="ScrewSettings"/> 的 Datum/Bore/Head/Geometry/Silver
    /// 由节点显示名迁移为节点永久 ID；校验/应用/删除影响扫描均留在扩展层，核心 Flow 不感知工站字段。
    /// </summary>
    public sealed class Station6418ProjectReferenceExtension : IProjectReferenceExtension
    {
        private const string ExtensionIdValue = "station6418.station-references";

        private static readonly string[] SettingFieldNames =
        {
            "Datum", "Bore", "Head", "Geometry", "Silver"
        };

        /// <summary>扩展唯一标识。</summary>
        public string ExtensionId
        {
            get { return ExtensionIdValue; }
        }

        /// <summary>升级前校验工站设置引用均可解析到流程内节点；不修改流程。</summary>
        public void ValidateFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
        {
            if (flow == null || context == null)
            {
                return;
            }

            StationData station = (object)flow.Station as StationData;
            ScrewSettings settings = station == null ? null : station.Settings;
            if (settings == null)
            {
                return;
            }

            foreach (string field in SettingFieldNames)
            {
                string value = GetSetting(settings, field);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                ProjectNode node;
                if (!context.TryGetLegacyNode(value, out node))
                {
                    context.AddError("STATION6418_REF_UNRESOLVED",
                        "工站设置 Station.Settings." + field + " 引用了不存在的节点：" + value);
                }
            }
        }

        /// <summary>将工站设置中的节点名称改写为节点永久 ID，并记录改写项。</summary>
        public void ApplyFlowMigration<TStation>(ProjectFlow<TStation> flow, ProjectReferenceMigrationContext context)
        {
            if (flow == null || context == null)
            {
                return;
            }

            StationData station = (object)flow.Station as StationData;
            ScrewSettings settings = station == null ? null : station.Settings;
            if (settings == null)
            {
                return;
            }

            foreach (string field in SettingFieldNames)
            {
                string value = GetSetting(settings, field);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                ProjectNode node;
                string nodeId;
                if (!context.TryGetLegacyNode(value, out node) || !context.TryResolveLegacyNodeId(value, out nodeId))
                {
                    context.AddError("STATION6418_REF_UNRESOLVED",
                        "工站设置 Station.Settings." + field + " 引用了不存在的节点：" + value);
                    continue;
                }

                if (!string.Equals(value, nodeId, StringComparison.Ordinal))
                {
                    SetSetting(settings, field, nodeId);
                    context.RecordRewrite(nodeId, node.Name, "Station.Settings." + field, value, nodeId);
                }
            }
        }

        /// <summary>上报工站设置中指向目标节点的引用（节点 ID 或 <c>@ID</c> 形式）。</summary>
        public void CollectFlowReferences<TStation>(
            ProjectFlow<TStation> flow,
            string targetNodeId,
            ProjectReferenceCollectionContext context)
        {
            if (flow == null || context == null || string.IsNullOrWhiteSpace(targetNodeId))
            {
                return;
            }

            StationData station = (object)flow.Station as StationData;
            ScrewSettings settings = station == null ? null : station.Settings;
            if (settings == null)
            {
                return;
            }

            foreach (string field in SettingFieldNames)
            {
                string value = GetSetting(settings, field);
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                string normalized = value.Trim();
                if (normalized.Length > 0 && normalized[0] == NodeIds.ReferencePrefix)
                {
                    normalized = normalized.Substring(1);
                }

                if (!string.Equals(normalized, targetNodeId, StringComparison.Ordinal))
                {
                    continue;
                }

                ProjectNode target;
                FlowNodeIdentity.TryResolveNode(flow, targetNodeId, out target);
                context.AddOccurrence(new NodeReferenceOccurrence(
                    string.Empty,
                    "Station.Settings",
                    "Station.Settings." + field,
                    value,
                    targetNodeId,
                    target == null ? string.Empty : target.Name,
                    string.Empty));
            }
        }

        private static string GetSetting(ScrewSettings settings, string field)
        {
            switch (field)
            {
                case "Datum":
                    return settings.Datum;
                case "Bore":
                    return settings.Bore;
                case "Head":
                    return settings.Head;
                case "Geometry":
                    return settings.Geometry;
                case "Silver":
                    return settings.Silver;
                default:
                    return null;
            }
        }

        private static void SetSetting(ScrewSettings settings, string field, string value)
        {
            switch (field)
            {
                case "Datum":
                    settings.Datum = value;
                    break;
                case "Bore":
                    settings.Bore = value;
                    break;
                case "Head":
                    settings.Head = value;
                    break;
                case "Geometry":
                    settings.Geometry = value;
                    break;
                case "Silver":
                    settings.Silver = value;
                    break;
            }
        }
    }
}
