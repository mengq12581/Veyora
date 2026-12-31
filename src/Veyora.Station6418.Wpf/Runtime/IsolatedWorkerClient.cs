using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using System;
using System.Threading;
using System.Threading.Tasks;
using Veyora.Core;
using Veyora.Station6418.Domain;
using Veyora.Station6418.Domain.Archive;

namespace Veyora.Station6418.Wpf.Runtime
{
    public interface IIsolatedWorkerClient
    {
        Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct);
        Task<OperationResult<StationCycleSummary>> RunCycleAsync(
            StationCycleRequest request, IProgress<StationCycleProgressEvent> progress, CancellationToken ct);
    }

    public sealed class IsolatedWorkerClient : IIsolatedWorkerClient
    {
        private const int KillWaitMs = 1500;
        private const int TaskKillWaitMs = 1500;
        private const int PostKillCheckWaitMs = 800;
        private const int PipeDrainTimeoutMs = 1500;

        private static readonly ConcurrentDictionary<int, Process> ActiveWorkers = new ConcurrentDictionary<int, Process>();

        private readonly string _executable;
        private readonly string _arguments;
        private readonly int _timeout;
        private readonly int _grace;

        public IsolatedWorkerClient(string executablePath = null, string arguments = "--inspect",
            int inactivityTimeoutMs = 30000, int cancelGraceTimeoutMs = 1500)
        {
            _executable = executablePath ?? typeof(IsolatedWorkerClient).Assembly.Location;
            _arguments = arguments;
            _timeout = inactivityTimeoutMs;
            _grace = cancelGraceTimeoutMs;
        }

        /// <summary>
        /// 强制终止本进程当前仍存活的全部检测子进程（含 taskkill 兜底），用于测试超时清理与退出收尾；
        /// 所有等待均有界，绝不无限阻塞。
        /// </summary>
        public static void TerminateActiveWorkers()
        {
            foreach (var pair in ActiveWorkers)
            {
                Terminate(pair.Value);
            }
        }

        public Task<OperationResult<StationCatalogSnapshot>> LoadCatalogAsync(string projectPath, CancellationToken ct)
            => ExecuteAsync<StationCatalogSnapshot>(new WorkerCommandEnvelope { Kind = "catalog", ProjectPath = projectPath }, null, ct);

        public Task<OperationResult<StationCycleSummary>> RunCycleAsync(
            StationCycleRequest request, IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
            => ExecuteAsync<StationCycleSummary>(new WorkerCommandEnvelope { Kind = "run", Request = request }, progress, ct);

        private Task<OperationResult<T>> ExecuteAsync<T>(WorkerCommandEnvelope command,
            IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
        {
            return Task.Run(async () =>
            {
                using (var child = new Process())
                {
                    bool started = false;
                    int childId = 0;
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        child.StartInfo = new ProcessStartInfo(_executable, _arguments)
                        {
                            UseShellExecute = false, CreateNoWindow = true,
                            RedirectStandardInput = true, RedirectStandardOutput = true,
                            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
                            StandardErrorEncoding = Encoding.UTF8
                        };
                        started = child.Start();
                        childId = child.Id;
                        ActiveWorkers[childId] = child;
                        return await MonitorAsync<T>(child, command, progress, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return OperationResult<T>.Canceled();
                    }
                    catch (Exception ex)
                    {
                        return Crash<T>(ex.Message);
                    }
                    finally
                    {
                        if (started && !SafeHasExited(child))
                            Terminate(child);
                        if (childId != 0)
                        {
                            Process removed;
                            ActiveWorkers.TryRemove(childId, out removed);
                        }
                    }
                }
            });
        }

        private async Task<OperationResult<T>> MonitorAsync<T>(Process child, WorkerCommandEnvelope command,
            IProgress<StationCycleProgressEvent> progress, CancellationToken ct)
        {
            var clock = Stopwatch.StartNew();
            long last = 0;
            var diagnostics = Task.Run(() => DrainAsync(child.StandardError));
            var output = Task.Run(async () =>
            {
                JObject terminal = null;
                string line;
                while ((line = await child.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    var message = WorkerMessageEnvelope.Decode(line);
                    if (message == null)
                        continue;

                    string kind = (string)message["Kind"];
                    if (kind == "begin" || kind == "point")
                    {
                        var point = message.ToObject<StationCycleProgressEvent>();
                        if (point.TotalHoles <= 0 || string.IsNullOrEmpty(point.RunId))
                            continue;
                        progress?.Report(point);
                    }
                    else if (kind == "error" || kind == (command.Kind == "run" ? "result" : "catalog"))
                    {
                        terminal = message;
                    }
                    else
                    {
                        continue;
                    }
                    Interlocked.Exchange(ref last, clock.ElapsedMilliseconds);
                }
                return terminal;
            });

            var send = Task.Run(() =>
            {
                child.StandardInput.WriteLine(command.Encode());
                child.StandardInput.Flush();
            });
            long? stopping = null;
            bool timeout = false;
            while (!SafeHasExited(child))
            {
                if (ct.IsCancellationRequested && !stopping.HasValue)
                {
                    stopping = clock.ElapsedMilliseconds;
                    // 关闭管道向子进程传递 EOF。原生算子卡死时仍由独立计时器兜底。
                    if (send.Status == TaskStatus.RanToCompletion)
                    {
                        try
                        {
                            child.StandardInput.Close();
                        }
                        catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                        {
                            Trace.TraceWarning("关闭检测子进程输入管道失败：" + ex.Message);
                        }
                    }
                }
                timeout = !stopping.HasValue && clock.ElapsedMilliseconds - Interlocked.Read(ref last) >= _timeout;
                if (timeout || clock.ElapsedMilliseconds - stopping >= _grace || output.IsFaulted)
                {
                    Terminate(child);
                    break;
                }
                await Task.Delay(20).ConfigureAwait(false);
            }

            // 强杀兜底之后对管道读取做有界等待，避免子进程/管道异常时父进程永久挂起。
            await WaitBounded(send, PipeDrainTimeoutMs).ConfigureAwait(false);
            JObject reply = await WaitBoundedResult(output, PipeDrainTimeoutMs).ConfigureAwait(false);
            string hint = await WaitBoundedResult(diagnostics, PipeDrainTimeoutMs).ConfigureAwait(false) ?? string.Empty;
            if (!SafeHasExited(child))
                return OperationResult<T>.Fail(OperationFailureKind.DeviceFault, "WORKER_KILL_FAILED",
                    "检测子进程未能在限定时间内终止，已放弃等待。");
            int exitCode = SafeExitCode(child);
            if (ct.IsCancellationRequested)
                return OperationResult<T>.Canceled("已停止检测");
            if (timeout)
                return OperationResult<T>.Fail(OperationFailureKind.DeviceFault, "WORKER_TIMEOUT", "检测子进程响应超时，已强行终止并回收资源。");
            if ((string)reply?["Kind"] == "error")
                return OperationResult<T>.Fail(reply["FailureKind"].ToObject<OperationFailureKind>(),
                    (string)reply["ErrorCode"], (string)reply["Message"]);
            if (exitCode != 0 || reply == null)
                return Crash<T>("代码 " + exitCode + " " + hint);
            return OperationResult<T>.Ok(reply.ToObject<T>());
        }

        private static OperationResult<T> Crash<T>(string hint)
            => OperationResult<T>.Fail(OperationFailureKind.DeviceFault, "WORKER_CRASHED", "检测子进程异常退出：" + hint);

        /// <summary>
        /// 有界强制终止子进程：先 TerminateProcess（Process.Kill），未退出时再以 taskkill /F /T 兜底；
        /// 全过程带超时且不向外抛出异常，返回是否确认已退出。
        /// </summary>
        private static bool Terminate(Process child)
        {
            if (SafeHasExited(child))
                return true;

            try
            {
                child.Kill();
            }
            catch (InvalidOperationException)
            {
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("终止检测子进程失败，尝试 taskkill 兜底：" + ex.Message);
            }

            if (WaitForExitQuietly(child, KillWaitMs))
                return true;

            try
            {
                int id = child.Id;
                using (var killer = new Process())
                {
                    killer.StartInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/F /T /PID " + id.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    {
                        UseShellExecute = false, CreateNoWindow = true,
                        RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    if (killer.Start())
                    {
                        killer.WaitForExit(TaskKillWaitMs);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("taskkill 强制终止检测子进程失败：" + ex.Message);
            }

            return WaitForExitQuietly(child, PostKillCheckWaitMs);
        }

        private static bool WaitForExitQuietly(Process child, int timeoutMs)
        {
            try
            {
                return child.WaitForExit(timeoutMs);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("等待检测子进程退出异常：" + ex.Message);
                return SafeHasExited(child);
            }
        }

        private static bool SafeHasExited(Process child)
        {
            try
            {
                return child.HasExited;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("读取检测子进程退出状态异常：" + ex.Message);
                return true;
            }
        }

        private static int SafeExitCode(Process child)
        {
            try
            {
                return child.HasExited ? child.ExitCode : -1;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("读取检测子进程退出码异常：" + ex.Message);
                return -1;
            }
        }

        private static async Task<bool> WaitBounded(Task task, int timeoutMs)
        {
            Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, task))
            {
                // 超时放弃等待后仍观察可能由管道释放引发的异常，避免 UnobservedTaskException。
                _ = task.ContinueWith(
                    t =>
                    {
                        if (t.IsFaulted && t.Exception != null)
                            Trace.TraceWarning("已放弃等待的管道任务异常：" + t.Exception.GetBaseException().Message);
                    },
                    TaskContinuationOptions.OnlyOnFaulted);
                return false;
            }
            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("等待子进程管道任务结束异常：" + ex.Message);
            }
            return true;
        }

        private static async Task<T> WaitBoundedResult<T>(Task<T> task, int timeoutMs)
        {
            if (!await WaitBounded(task, timeoutMs).ConfigureAwait(false))
                return default(T);
            return task.Status == TaskStatus.RanToCompletion ? task.Result : default(T);
        }

        private static async Task<string> DrainAsync(StreamReader reader)
        {
            var buffer = new char[1024];
            var hint = new StringBuilder();
            int n;
            while ((n = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                hint.Append(buffer, 0, Math.Min(n, 8192 - hint.Length));
            return hint.ToString();
        }
    }
}
