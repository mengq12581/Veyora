using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Newtonsoft.Json.Linq;

using Veyora.Core;
using Veyora.Core.Contracts;
using Veyora.Flow;

namespace Veyora.Tests.Flow
{
    internal static class FlowTestKit
    {
        public static string BaselineDirectory
        {
            get
            {
                return Environment.GetEnvironmentVariable("VEYORA_BASELINE") ??
                    Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                        @"..\..\..\..\..\..\..\6418-bot-work\golden-baseline"));
            }
        }

        public static ProjectFlow<object> NewFlow(string name = "测试流程")
        {
            return new ProjectFlow<object> { Name = name };
        }

        public static ProjectNode Step(string toolTypeId, string name, JObject parameters = null, bool isEnabled = true)
        {
            return new ProjectNode
            {
                ToolTypeId = toolTypeId,
                Name = name,
                IsEnabled = isEnabled,
                Parameters = parameters ?? new JObject()
            };
        }

        public static ConditionBlockNode Condition(
            string name,
            JObject parameters,
            IList<ProjectNode> then = null,
            IList<ProjectNode> @else = null,
            bool isEnabled = true)
        {
            var node = new ConditionBlockNode
            {
                Name = name,
                IsEnabled = isEnabled,
                Parameters = parameters ?? new JObject()
            };
            if (then != null)
            {
                node.Then = new List<ProjectNode>(then);
            }

            if (@else != null)
            {
                node.Else = new List<ProjectNode>(@else);
            }

            return node;
        }

        public static LoopBlockNode Loop(
            string name,
            JObject parameters,
            IList<ProjectNode> body = null,
            bool isEnabled = true)
        {
            var node = new LoopBlockNode
            {
                Name = name,
                IsEnabled = isEnabled,
                Parameters = parameters ?? new JObject()
            };
            if (body != null)
            {
                node.Body = new List<ProjectNode>(body);
            }

            return node;
        }

        public static JObject LegacyConditionParams(string left1, string op1, string right1,
            string left2 = null, string op2 = null, string right2 = null)
        {
            var parameters = new JObject
            {
                ["mFuncStr1"] = left1,
                ["mFuncType1"] = op1,
                ["mFuncData1"] = right1
            };
            if (left2 != null)
            {
                parameters["mFuncStr2"] = left2;
            }

            if (op2 != null)
            {
                parameters["mFuncType2"] = op2;
            }

            if (right2 != null)
            {
                parameters["mFuncData2"] = right2;
            }

            return parameters;
        }

        public static FlowExecutor CreateExecutor(FlowNodeHandlerRegistry registry = null, IVeyoraLogger logger = null)
        {
            return new FlowExecutor(registry ?? FlowNodeHandlerRegistry.CreateBuiltIn(), logger ?? NullVeyoraLogger.Instance);
        }

        public static IEnumerable<ProjectNode> WalkNodes(IEnumerable<ProjectNode> nodes)
        {
            if (nodes == null)
            {
                yield break;
            }

            foreach (ProjectNode node in nodes)
            {
                if (node == null)
                {
                    continue;
                }

                yield return node;
                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    foreach (ProjectNode child in WalkNodes(condition.Then))
                    {
                        yield return child;
                    }

                    foreach (ProjectNode child in WalkNodes(condition.Else))
                    {
                        yield return child;
                    }

                    continue;
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    foreach (ProjectNode child in WalkNodes(loop.Body))
                    {
                        yield return child;
                    }
                }
            }
        }
    }

    internal sealed class DelegateNodeHandler : IFlowNodeHandler
    {
        private readonly Func<FlowNodeExecutionRequest, CancellationToken, Task<OperationResult>> _execute;
        private int _invocations;

        public DelegateNodeHandler(string toolTypeId, Func<FlowNodeExecutionRequest, CancellationToken, Task<OperationResult>> execute)
        {
            if (execute == null)
            {
                throw new ArgumentNullException(nameof(execute));
            }

            ToolTypeId = toolTypeId;
            _execute = execute;
        }

        public string ToolTypeId { get; }

        public int Invocations
        {
            get { return Volatile.Read(ref _invocations); }
        }

        public static DelegateNodeHandler Sync(string toolTypeId, Func<FlowNodeExecutionRequest, OperationResult> execute)
        {
            return new DelegateNodeHandler(toolTypeId, (request, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(execute(request));
            });
        }

        public Task<OperationResult> ExecuteAsync(FlowNodeExecutionRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _invocations);
            return _execute(request, ct);
        }
    }

    internal sealed class TrackedDisposable : IDisposable
    {
        private readonly string _name;
        private readonly List<string> _log;
        private int _disposeCount;

        public TrackedDisposable(string name, List<string> log = null)
        {
            _name = name;
            _log = log;
        }

        public int DisposeCount
        {
            get { return Volatile.Read(ref _disposeCount); }
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _disposeCount);
            if (_log != null)
            {
                lock (_log)
                {
                    _log.Add(_name);
                }
            }
        }
    }

    internal sealed class CollectingLogSink : ILogSink
    {
        private readonly List<LogEntry> _entries = new List<LogEntry>();

        public LogEntry[] Snapshot()
        {
            lock (_entries)
            {
                return _entries.ToArray();
            }
        }

        public void Write(LogEntry entry)
        {
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }
    }
}
