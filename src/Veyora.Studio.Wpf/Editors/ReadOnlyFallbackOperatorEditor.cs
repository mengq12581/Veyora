using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Debugging;

namespace Veyora.Studio.Wpf.Editors
{
    /// <summary>只读兜底编辑器展示的单条参数键值（纯数据，不引用任何 WPF 控件）。</summary>
    public sealed class ReadOnlyFallbackParameterEntry
    {
        /// <summary>初始化参数展示条目。</summary>
        public ReadOnlyFallbackParameterEntry(string key, string value)
        {
            Key = key ?? string.Empty;
            Value = value ?? string.Empty;
        }

        /// <summary>参数键名。</summary>
        public string Key { get; }

        /// <summary>参数的只读文本值（结构对象输出紧凑 JSON 文本）。</summary>
        public string Value { get; }
    }

    /// <summary>只读兜底编辑器展示的单条输出端口定义（纯数据，不引用任何 WPF 控件）。</summary>
    public sealed class ReadOnlyFallbackPortEntry
    {
        /// <summary>初始化输出端口展示条目。</summary>
        public ReadOnlyFallbackPortEntry(string name, string displayName, ToolPortValueKind valueKind)
        {
            Name = name ?? string.Empty;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? Name : displayName;
            ValueKind = valueKind;
            ValueKindText = DescribeValueKind(valueKind);
        }

        /// <summary>端口名（数据总线端口键）。</summary>
        public string Name { get; }

        /// <summary>端口显示名。</summary>
        public string DisplayName { get; }

        /// <summary>端口值种类。</summary>
        public ToolPortValueKind ValueKind { get; }

        /// <summary>端口值种类的中文说明。</summary>
        public string ValueKindText { get; }

        private static string DescribeValueKind(ToolPortValueKind valueKind)
        {
            switch (valueKind)
            {
                case ToolPortValueKind.Any:
                    return "任意";
                case ToolPortValueKind.Number:
                    return "数值";
                case ToolPortValueKind.Integer:
                    return "整数";
                case ToolPortValueKind.Boolean:
                    return "布尔";
                case ToolPortValueKind.Text:
                    return "文本";
                case ToolPortValueKind.Image:
                    return "图像";
                case ToolPortValueKind.Pose:
                    return "位姿";
                case ToolPortValueKind.Circle:
                    return "圆";
                case ToolPortValueKind.Point:
                    return "点";
                case ToolPortValueKind.Line:
                    return "直线";
                case ToolPortValueKind.Region:
                    return "区域";
                case ToolPortValueKind.AffineMatrix:
                    return "仿射矩阵";
                default:
                    return valueKind.ToString();
            }
        }
    }

    /// <summary>
    /// 无工厂、工厂异常或返回非法实例时的只读兜底编辑器：
    /// 仅以纯只读数据结构展示当前节点参数键值与输出端口定义，不提供任何写入、校验同步或字段聚焦能力。
    /// </summary>
    public sealed class ReadOnlyFallbackOperatorEditor : IStudioOperatorEditor
    {
        private readonly OperatorEditorContext _context;
        private readonly List<ReadOnlyFallbackParameterEntry> _parameterEntries = new List<ReadOnlyFallbackParameterEntry>();
        private readonly List<ReadOnlyFallbackPortEntry> _outputPortEntries = new List<ReadOnlyFallbackPortEntry>();
        private readonly ReadOnlyCollection<ReadOnlyFallbackParameterEntry> _parameterEntriesView;
        private readonly ReadOnlyCollection<ReadOnlyFallbackPortEntry> _outputPortEntriesView;
        private readonly IReadOnlyList<OperatorEditorTabDescriptor> _tabs;
        private int _disposed;

        /// <summary>创建只读兜底编辑器并按上下文初始草稿填充参数与输出端口展示。</summary>
        public ReadOnlyFallbackOperatorEditor(OperatorEditorContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException(nameof(context));
            }

            _context = context;
            _parameterEntriesView = new ReadOnlyCollection<ReadOnlyFallbackParameterEntry>(_parameterEntries);
            _outputPortEntriesView = new ReadOnlyCollection<ReadOnlyFallbackPortEntry>(_outputPortEntries);
            _tabs = new ReadOnlyCollection<OperatorEditorTabDescriptor>(new List<OperatorEditorTabDescriptor>
            {
                new OperatorEditorTabDescriptor("parameters", "参数（只读）", _parameterEntriesView),
                new OperatorEditorTabDescriptor("outputs", "输出端口（只读）", _outputPortEntriesView)
            });
            RebuildRows(context.DraftNode);
        }

        /// <inheritdoc />
        public string ToolTypeId
        {
            get { return _context.ToolTypeId; }
        }

        /// <inheritdoc />
        public bool IsReadOnlyFallback
        {
            get { return true; }
        }

        /// <inheritdoc />
        public IReadOnlyList<OperatorEditorTabDescriptor> Tabs
        {
            get { return _tabs; }
        }

        /// <summary>初始化上下文（只读能力视图）。</summary>
        public OperatorEditorContext Context
        {
            get { return _context; }
        }

        /// <summary>当前展示的参数键值条目（只读视图，随 ReloadFromDraft 原位刷新）。</summary>
        public IReadOnlyList<ReadOnlyFallbackParameterEntry> ParameterEntries
        {
            get { return _parameterEntriesView; }
        }

        /// <summary>当前展示的输出端口定义条目（只读视图）。</summary>
        public IReadOnlyList<ReadOnlyFallbackPortEntry> OutputPortEntries
        {
            get { return _outputPortEntriesView; }
        }

        /// <summary>最近一次应用到本编辑器的试算代际号；尚未收到试算结果时为 0。</summary>
        public long LastTrialGenerationId { get; private set; }

        /// <summary>最近一次试算结果的目标节点运行状态。</summary>
        public string LastTrialMessage { get; private set; } = string.Empty;

        /// <summary>最近一次试算结果的节点运行语义（尚未收到时为 NotRun）。</summary>
        public StudioNodeRunState LastTrialNodeState { get; private set; } = StudioNodeRunState.NotRun;

        /// <inheritdoc />
        public OperatorEditorValidationSummary ValidateAndSyncToDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            return OperatorEditorValidationSummary.Valid;
        }

        /// <inheritdoc />
        public void ReloadFromDraft(ProjectNode draftNode)
        {
            ThrowIfDisposed();
            if (draftNode == null)
            {
                throw new ArgumentNullException(nameof(draftNode));
            }

            RebuildRows(draftNode);
        }

        /// <inheritdoc />
        public void OnTrialResultApplied(OperatorEditorTrialSnapshot trialSnapshot)
        {
            ThrowIfDisposed();
            if (trialSnapshot == null)
            {
                throw new ArgumentNullException(nameof(trialSnapshot));
            }

            // 只记录纯值元数据，不持有快照或显示帧，避免与宿主的所有权冲突。
            LastTrialGenerationId = trialSnapshot.GenerationId;
            LastTrialNodeState = trialSnapshot.NodeState;
            LastTrialMessage = trialSnapshot.Message ?? string.Empty;
        }

        /// <inheritdoc />
        public bool TryFocusField(string tabKey, string fieldKey)
        {
            return false;
        }

        /// <summary>释放兜底编辑器；重复调用幂等安全。</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _parameterEntries.Clear();
            _outputPortEntries.Clear();
        }

        private void RebuildRows(ProjectNode draftNode)
        {
            _parameterEntries.Clear();
            JObject parameters = draftNode == null ? null : draftNode.Parameters;
            if (parameters != null)
            {
                foreach (JProperty property in parameters.Properties())
                {
                    _parameterEntries.Add(new ReadOnlyFallbackParameterEntry(property.Name, FormatValue(property.Value)));
                }
            }

            _outputPortEntries.Clear();
            VisionToolDescriptor descriptor = _context.Descriptor;
            if (descriptor != null && descriptor.Outputs != null)
            {
                for (int i = 0; i < descriptor.Outputs.Count; i++)
                {
                    PortDescriptor port = descriptor.Outputs[i];
                    if (port != null)
                    {
                        _outputPortEntries.Add(new ReadOnlyFallbackPortEntry(port.Name, port.DisplayName, port.ValueKind));
                    }
                }
            }
        }

        private static string FormatValue(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null || token.Type == JTokenType.Undefined)
            {
                return string.Empty;
            }

            var value = token as JValue;
            if (value != null)
            {
                if (value.Value == null)
                {
                    return string.Empty;
                }

                var formattable = value.Value as IFormattable;
                return formattable != null
                    ? formattable.ToString(null, CultureInfo.InvariantCulture)
                    : Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return token.ToString(Formatting.None);
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(ReadOnlyFallbackOperatorEditor));
            }
        }
    }
}
