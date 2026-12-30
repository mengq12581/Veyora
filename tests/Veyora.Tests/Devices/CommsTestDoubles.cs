using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Veyora.Devices.Comms;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 通信测试配置工厂。
    /// </summary>
    internal static class CommsTestFactory
    {
        public static CommsChannelConfig CreateConfig(
            bool writeEnabled,
            string endpoint = "sim://plc",
            StationCommsRole role = StationCommsRole.Plc,
            int connectTimeoutMs = 1000,
            int readWriteTimeoutMs = 1000)
        {
            return new CommsChannelConfig("Ch-" + role, role, endpoint, connectTimeoutMs, readWriteTimeoutMs, writeEnabled);
        }
    }

    /// <summary>
    /// 本地回环按行 TCP 服务端：用于真实 socket 收发、断连与慢响应测试。
    /// </summary>
    internal sealed class LoopbackLineServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Func<string, CancellationToken, Task<string>> _handler;
        private readonly object _gate = new object();
        private readonly List<string> _received = new List<string>();
        private int _acceptedClientCount;
        private int _closedClientCount;

        public LoopbackLineServer(Func<string, CancellationToken, Task<string>> handler)
        {
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public int Port { get; }

        public int AcceptedClientCount => Volatile.Read(ref _acceptedClientCount);

        public int ClosedClientCount => Volatile.Read(ref _closedClientCount);

        /// <summary>
        /// 可选原始响应写出器，用于模拟 TCP 分包写出等场景；设置后不再调用 <c>_handler</c>。
        /// </summary>
        public Func<string, Stream, CancellationToken, Task> RawResponseWriter { get; set; }

        public IReadOnlyList<string> ReceivedLines
        {
            get
            {
                lock (_gate)
                {
                    return _received.ToArray();
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try
            {
                _listener.Stop();
            }
            catch (SocketException)
            {
                // 监听器已关闭时忽略。
            }
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    return;
                }

                Interlocked.Increment(ref _acceptedClientCount);
                Task ignored = HandleClientAsync(client, ct);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await HandleClientCoreAsync(client, ct).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Increment(ref _closedClientCount);
                }
            }
        }

        private async Task HandleClientCoreAsync(TcpClient client, CancellationToken ct)
        {
            try
            {
                using (NetworkStream stream = client.GetStream())
                    using (StreamReader reader = new StreamReader(stream, new UTF8Encoding(false), false, 1024, true))
                using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, true))
                {
                    writer.AutoFlush = true;
                    writer.NewLine = "\r\n";
                    while (!ct.IsCancellationRequested)
                    {
                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (line == null)
                        {
                            return;
                        }

                        lock (_gate)
                        {
                            _received.Add(line);
                        }

                        if (RawResponseWriter != null)
                        {
                            await RawResponseWriter(line, stream, ct).ConfigureAwait(false);
                            continue;
                        }

                        string response;
                        try
                        {
                            response = await _handler(line, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }

                        if (response == null)
                        {
                            return;
                        }

                        await writer.WriteLineAsync(response).ConfigureAwait(false);
                    }
                }
            }
            catch (IOException)
            {
                // 客户端主动断开。
            }
            catch (SocketException)
            {
                // 客户端重置连接。
            }
            catch (ObjectDisposedException)
            {
                // 服务端关闭监听。
            }
        }
    }
}
