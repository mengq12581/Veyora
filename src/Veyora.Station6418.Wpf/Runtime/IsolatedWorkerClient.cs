using System.Diagnostics;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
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
                        if (started && !child.HasExited)
                            Terminate(child);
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
            while (!child.HasExited)
            {
                if (ct.IsCancellationRequested && !stopping.HasValue)
                {
                    stopping = clock.ElapsedMilliseconds;
                    // 关闭管道向子进程传递 EOF。原生算子卡死时仍由独立计时器兜底。
                    if (send.Status == TaskStatus.RanToCompletion)
                        child.StandardInput.Close();
                }
                timeout = !stopping.HasValue && clock.ElapsedMilliseconds - Interlocked.Read(ref last) >= _timeout;
                if (timeout || clock.ElapsedMilliseconds - stopping >= _grace || output.IsFaulted)
                {
                    Terminate(child);
                    break;
                }
                await Task.Delay(20).ConfigureAwait(false);
            }

            try
            {
                await send.ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                Trace.TraceWarning(ex.Message);
            }
            var reply = await output.ConfigureAwait(false);
            string hint = await diagnostics.ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return OperationResult<T>.Canceled("已停止检测");
            if (timeout)
                return OperationResult<T>.Fail(OperationFailureKind.DeviceFault, "WORKER_TIMEOUT", "检测子进程响应超时，已强行终止并回收资源。");
            if ((string)reply?["Kind"] == "error")
                return OperationResult<T>.Fail(reply["FailureKind"].ToObject<OperationFailureKind>(),
                    (string)reply["ErrorCode"], (string)reply["Message"]);
            if (child.ExitCode != 0 || reply == null)
                return Crash<T>("代码 " + child.ExitCode + " " + hint);
            return OperationResult<T>.Ok(reply.ToObject<T>());
        }

        private static OperationResult<T> Crash<T>(string hint)
            => OperationResult<T>.Fail(OperationFailureKind.DeviceFault, "WORKER_CRASHED", "检测子进程异常退出：" + hint);

        private static void Terminate(Process child)
        {
            try
            {
                child.Kill();
            }
            catch (InvalidOperationException) when (child.HasExited)
            {
                return;
            }
            if (!child.WaitForExit(1500))
                throw new TimeoutException("无法确认检测进程已退出");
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
