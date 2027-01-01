using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Devices;
using Veyora.Devices.Comms;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 本地回环 TCP 通信通道：真实收发、写使能门限、读回校验不重发、断连、超时与取消。
    /// </summary>
    [TestClass]
    public sealed class TcpCommsChannelTests
    {
        private static async Task<TcpStationCommsChannel> ConnectAsync(LoopbackLineServer server, bool writeEnabled = true)
        {
            CommsChannelConfig config = new CommsChannelConfig(
                "PLC-tcp",
                StationCommsRole.Plc,
                "127.0.0.1:" + server.Port,
                1000,
                1000,
                writeEnabled);
            TcpStationCommsChannel channel = new TcpStationCommsChannel(config);
            OperationResult connected = await channel.ConnectAsync(CancellationToken.None);
            Assert.IsTrue(connected.IsSuccess, connected.Message);
            return channel;
        }

        [TestMethod]
        public void Constructor_InvalidEndpoint_ThrowsArgumentException()
        {
            foreach (string endpoint in new[] { "127.0.0.1", "127.0.0.1:abc", ":5000", "127.0.0.1:70000", "127.0.0.1:0" })
            {
                CommsChannelConfig config = new CommsChannelConfig("PLC", StationCommsRole.Plc, endpoint);
                Assert.ThrowsException<ArgumentException>(() => new TcpStationCommsChannel(config), endpoint);
            }
        }

        [TestMethod]
        public async Task RequestResponse_LoopbackRoundTrip()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("ACK:" + line)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> result = await channel.RequestResponseAsync("SET 1", 1000, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual("ACK:SET 1", result.Value);
                Assert.AreEqual(DeviceConnectionState.Connected, channel.ConnectionState);
                CollectionAssert.AreEqual(new[] { "SET 1" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task SendThenReceiveLine_WorksAcrossSeparateCalls()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(
                (line, ct) => Task.FromResult(line == "GET" ? "VALUE" : "UNEXPECTED")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult sent = await channel.SendAsync("GET", CancellationToken.None);
                Assert.IsTrue(sent.IsSuccess, sent.Message);

                OperationResult<string> received = await channel.ReceiveLineAsync(1000, CancellationToken.None);
                Assert.IsTrue(received.IsSuccess, received.Message);
                Assert.AreEqual("VALUE", received.Value);
                CollectionAssert.AreEqual(new[] { "GET" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task ReceiveLine_KeepsLeftoverBufferedLines()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(
                (line, ct) => Task.FromResult("LINE1\nLINE2")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> first = await channel.RequestResponseAsync("BATCH", 1000, CancellationToken.None);
                OperationResult<string> second = await channel.ReceiveLineAsync(500, CancellationToken.None);

                Assert.IsTrue(first.IsSuccess, first.Message);
                Assert.AreEqual("LINE1", first.Value);
                Assert.IsTrue(second.IsSuccess, second.Message);
                Assert.AreEqual("LINE2", second.Value);
                CollectionAssert.AreEqual(new[] { "BATCH" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task WriteDisabled_ReturnsFaultAndSendsNoBytes()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("OK")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server, writeEnabled: false))
            {
                OperationResult send = await channel.SendAsync("X", CancellationToken.None);
                OperationResult<string> request = await channel.RequestResponseAsync("Y", 500, CancellationToken.None);
                OperationResult verified = await channel.WriteVerifiedAsync("Z", text => true, 500, CancellationToken.None);

                Assert.AreEqual(OperationFailureKind.DeviceFault, send.FailureKind);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, send.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, request.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, verified.ErrorCode);
                await Task.Delay(80);
                Assert.AreEqual(0, server.ReceivedLines.Count);
            }
        }

        [TestMethod]
        public async Task WriteVerified_SuccessReadsBackMatchingValue()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult(line)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                string observed = null;
                OperationResult result = await channel.WriteVerifiedAsync(
                    "SET 1",
                    readback =>
                    {
                        observed = readback;
                        return readback == "SET 1";
                    },
                    1000,
                    CancellationToken.None);

                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual("SET 1", observed);
                CollectionAssert.AreEqual(new[] { "SET 1" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task WriteVerified_ReadbackMismatch_FaultsAndServerReceivesExactlyOnce()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("SET 0")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult result = await channel.WriteVerifiedAsync(
                    "SET 1",
                    readback => readback == "SET 1",
                    1000,
                    CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ReadbackMismatch, result.ErrorCode);
                CollectionAssert.AreEqual(new[] { "SET 1" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task RemoteClose_ReturnsDisconnectedFault()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(
                (line, ct) => Task.FromResult<string>(null)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> result = await channel.RequestResponseAsync("BYE", 1000, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Disconnected, result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }

        [TestMethod]
        public async Task SlowResponse_CancelReturnsUserCanceledPromptlyAndAbortsConnection()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(async (line, ct) =>
            {
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return "LATE";
            }))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                Task<OperationResult<string>> pending = channel.RequestResponseAsync("SLOW", 10000, cts.Token);
                await Task.Delay(50);
                cts.Cancel();
                OperationResult<string> result = await pending;
                stopwatch.Stop();

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                Assert.AreEqual("USER_CANCELED", result.ErrorCode);
                Assert.IsTrue(stopwatch.ElapsedMilliseconds < 1000, "取消应立即返回，实际耗时 " + stopwatch.ElapsedMilliseconds + " ms");
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }

        [TestMethod]
        public async Task ReceiveLine_CancelReturnsUserCanceled()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(
                (line, ct) => Task.FromResult<string>(null)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Task<OperationResult<string>> pending = channel.ReceiveLineAsync(10000, cts.Token);
                await Task.Delay(50);
                cts.Cancel();
                OperationResult<string> result = await pending;

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
            }
        }

        [TestMethod]
        public async Task SlowResponse_TimeoutReturnsDeviceFaultTimeout()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(async (line, ct) =>
            {
                await Task.Delay(5000, ct).ConfigureAwait(false);
                return "LATE";
            }))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> result = await channel.RequestResponseAsync("SLOW", 60, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }

        [TestMethod]
        public async Task ConnectFailure_ReturnsDeviceFault()
        {
            int unusedPort;
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            unusedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            CommsChannelConfig config = new CommsChannelConfig(
                "PLC-tcp",
                StationCommsRole.Plc,
                "127.0.0.1:" + unusedPort,
                8000,
                1000,
                true);
            using (TcpStationCommsChannel channel = new TcpStationCommsChannel(config))
            {
                OperationResult result = await channel.ConnectAsync(CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ConnectFailed, result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }

        [TestMethod]
        public async Task Connect_PreCanceledToken_ReturnsUserCanceled()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("OK")))
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                CommsChannelConfig config = new CommsChannelConfig(
                    "PLC-tcp",
                    StationCommsRole.Plc,
                    "127.0.0.1:" + server.Port,
                    1000,
                    1000,
                    true);
                using (TcpStationCommsChannel channel = new TcpStationCommsChannel(config))
                {
                    cts.Cancel();
                    OperationResult result = await channel.ConnectAsync(cts.Token);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                }
            }
        }

        [TestMethod]
        public async Task DisconnectThenReconnect_Works()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("ECHO:" + line)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                Assert.IsTrue((await channel.RequestResponseAsync("A", 1000, CancellationToken.None)).IsSuccess);

                OperationResult disconnected = await channel.DisconnectAsync(CancellationToken.None);
                Assert.IsTrue(disconnected.IsSuccess);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);

                OperationResult<string> whileDown = await channel.RequestResponseAsync("B", 500, CancellationToken.None);
                Assert.AreEqual(CommsErrorCodes.NotConnected, whileDown.ErrorCode);

                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                OperationResult<string> reconnected = await channel.RequestResponseAsync("C", 1000, CancellationToken.None);
                Assert.IsTrue(reconnected.IsSuccess, reconnected.Message);
                Assert.AreEqual("ECHO:C", reconnected.Value);
                CollectionAssert.AreEqual(new[] { "A", "C" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task ConcurrentRequests_AreSerializedAndKeepRequestResponsePairing()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("R" + line)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                Task<OperationResult<string>> first = channel.RequestResponseAsync("A", 2000, CancellationToken.None);
                Task<OperationResult<string>> second = channel.RequestResponseAsync("B", 2000, CancellationToken.None);

                OperationResult<string>[] results = await Task.WhenAll(first, second);

                Assert.IsTrue(results[0].IsSuccess && results[0].Value == "RA", results[0].Message);
                Assert.IsTrue(results[1].IsSuccess && results[1].Value == "RB", results[1].Message);
                Assert.AreEqual(2, server.ReceivedLines.Count);
            }
        }

        [TestMethod]
        public async Task InvalidPayloadAndTimeout_ReturnValidationErrors()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("OK")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult nullPayload = await channel.SendAsync(null, CancellationToken.None);
                OperationResult lineBreak = await channel.SendAsync("A\r\nB", CancellationToken.None);
                OperationResult<string> emptyRequest = await channel.RequestResponseAsync("", 500, CancellationToken.None);
                OperationResult<string> zeroTimeout = await channel.ReceiveLineAsync(0, CancellationToken.None);
                OperationResult nullVerify = await channel.WriteVerifiedAsync("X", null, 500, CancellationToken.None);

                Assert.AreEqual(OperationFailureKind.ValidationError, nullPayload.FailureKind);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, nullPayload.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, lineBreak.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, emptyRequest.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidTimeout, zeroTimeout.ErrorCode);
                Assert.AreEqual(OperationFailureKind.ValidationError, nullVerify.FailureKind);
                await Task.Delay(60);
                Assert.AreEqual(0, server.ReceivedLines.Count);
            }
        }

        [TestMethod]
        public async Task FragmentedResponse_IsReassembledAcrossReads()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult<string>(null)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                server.RawResponseWriter = async (line, stream, ct) =>
                {
                    byte[] first = Encoding.UTF8.GetBytes("PART");
                    byte[] second = Encoding.UTF8.GetBytes("IAL\r\n");
                    await stream.WriteAsync(first, 0, first.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    await Task.Delay(40, ct).ConfigureAwait(false);
                    await stream.WriteAsync(second, 0, second.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                };

                OperationResult<string> result = await channel.RequestResponseAsync("FRAG", 2000, CancellationToken.None);

                Assert.IsTrue(result.IsSuccess, result.Message);
                Assert.AreEqual("PARTIAL", result.Value);
                CollectionAssert.AreEqual(new[] { "FRAG" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task ConcurrentConnectCalls_AreSerializedAndAcceptSingleClient()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("ACK:" + line)))
            {
                CommsChannelConfig config = new CommsChannelConfig(
                    "PLC-tcp",
                    StationCommsRole.Plc,
                    "127.0.0.1:" + server.Port,
                    1000,
                    1000,
                    true);
                using (TcpStationCommsChannel channel = new TcpStationCommsChannel(config))
                {
                    Task<OperationResult>[] connects = new Task<OperationResult>[5];
                    for (int i = 0; i < connects.Length; i++)
                    {
                        connects[i] = channel.ConnectAsync(CancellationToken.None);
                    }

                    OperationResult[] results = await Task.WhenAll(connects);
                    foreach (OperationResult result in results)
                    {
                        Assert.IsTrue(result.IsSuccess, result.Message);
                    }

                    Assert.AreEqual(DeviceConnectionState.Connected, channel.ConnectionState);
                    // 服务端接受与计数在后台异步完成，5 次 ConnectAsync 返回时未必已完成接受；
                    // 以 PING/ACK 往返确认服务端已接受并处理该连接，再精确校验只接受 1 个客户端，避免重复建连漏检。
                    OperationResult<string> ping = await channel.RequestResponseAsync("PING", 1000, CancellationToken.None);
                    Assert.IsTrue(ping.IsSuccess, ping.Message);
                    Assert.AreEqual("ACK:PING", ping.Value);
                    Assert.AreEqual(1, server.AcceptedClientCount);
                }
            }
        }

        [TestMethod]
        public async Task ConnectDisposeRace_ClosesAcceptedSocketsAndReturnsWithoutHanging()
        {
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult("OK")))
            {
                for (int i = 0; i < 10; i++)
                {
                    CommsChannelConfig config = new CommsChannelConfig(
                        "PLC-tcp",
                        StationCommsRole.Plc,
                        "127.0.0.1:" + server.Port,
                        1000,
                        1000,
                        true);
                    TcpStationCommsChannel channel = new TcpStationCommsChannel(config);
                    Task<OperationResult> connectTask = channel.ConnectAsync(CancellationToken.None);
                    channel.Dispose();

                    Task completed = await Task.WhenAny(connectTask, Task.Delay(2000));
                    Assert.AreSame(connectTask, completed, "Dispose 后连接任务必须及时收敛");
                    OperationResult result = await connectTask;
                    if (result.IsSuccess)
                    {
                        Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
                    }
                    else
                    {
                        Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                        Assert.AreEqual(CommsErrorCodes.Disposed, result.ErrorCode);
                    }

                    Assert.IsTrue(
                        await AsyncWait.UntilAsync(() => server.AcceptedClientCount == server.ClosedClientCount, 2000),
                        "已接受的套接字必须全部关闭，不得泄漏");
                }
            }
        }

        [TestMethod]
        public async Task RequestResponse_TimeoutAfterWrite_AbortsConnectionPreventingStaleResponse()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(async (line, ct) =>
            {
                if (line == "SLOW")
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    return "LATE";
                }

                return "OK:" + line;
            }))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> timedOut = await channel.RequestResponseAsync("SLOW", 60, CancellationToken.None);
                Assert.IsFalse(timedOut.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, timedOut.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, timedOut.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);

                // 等迟到应答到达服务端写出侧，确认旧连接已断、不会被下一次请求误读。
                await Task.Delay(260);
                OperationResult<string> nextBeforeReconnect = await channel.RequestResponseAsync("NEXT", 300, CancellationToken.None);
                Assert.IsFalse(nextBeforeReconnect.IsSuccess);
                Assert.AreEqual(CommsErrorCodes.NotConnected, nextBeforeReconnect.ErrorCode);
                Assert.IsNull(nextBeforeReconnect.Value);

                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                OperationResult<string> nextAfterReconnect = await channel.RequestResponseAsync("NEXT", 500, CancellationToken.None);
                Assert.IsTrue(nextAfterReconnect.IsSuccess, nextAfterReconnect.Message);
                Assert.AreEqual("OK:NEXT", nextAfterReconnect.Value);
            }
        }

        [TestMethod]
        public async Task WriteVerified_TimeoutAfterWrite_AbortsConnectionAndNeverResends()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(async (line, ct) =>
            {
                if (line == "SET 1")
                {
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    return "SET 1";
                }

                return "OK";
            }))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult timedOut = await channel.WriteVerifiedAsync(
                    "SET 1",
                    readback => readback == "SET 1",
                    60,
                    CancellationToken.None);

                Assert.IsFalse(timedOut.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, timedOut.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, timedOut.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
                Assert.AreEqual(1, server.ReceivedLines.Count);

                await Task.Delay(260);
                OperationResult timedOutAgain = await channel.WriteVerifiedAsync(
                    "SET 1",
                    readback => readback == "SET 1",
                    300,
                    CancellationToken.None);
                Assert.AreEqual(CommsErrorCodes.NotConnected, timedOutAgain.ErrorCode);

                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                OperationResult afterReconnect = await channel.WriteVerifiedAsync(
                    "SET 2",
                    readback => readback == "OK",
                    500,
                    CancellationToken.None);
                Assert.IsTrue(afterReconnect.IsSuccess, afterReconnect.Message);
                CollectionAssert.AreEqual(new[] { "SET 1", "SET 2" }, server.ReceivedLines.ToArray());
            }
        }

        [TestMethod]
        public async Task ReceiveBufferOverflow_DisconnectsAndReturnsDeviceFault()
        {
            string oversized = new string('A', TcpStationCommsChannel.DefaultMaxReceiveBufferBytes + 4096);
            using (LoopbackLineServer server = new LoopbackLineServer((line, ct) => Task.FromResult(oversized)))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                OperationResult<string> result = await channel.RequestResponseAsync("BIG", 3000, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ReceiveBufferOverflow, result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }

        [TestMethod]
        public async Task MaxReceiveBufferBytes_RejectsOversizedLineAndInvalidLimit()
        {
            using (LoopbackLineServer server = new LoopbackLineServer(
                (line, ct) => Task.FromResult(line == "BIG" ? new string('B', 200) : "OK")))
            using (TcpStationCommsChannel channel = await ConnectAsync(server))
            {
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => channel.MaxReceiveBufferBytes = 0);
                Assert.AreEqual(TcpStationCommsChannel.DefaultMaxReceiveBufferBytes, channel.MaxReceiveBufferBytes);

                channel.MaxReceiveBufferBytes = 64;
                OperationResult<string> result = await channel.RequestResponseAsync("BIG", 1000, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ReceiveBufferOverflow, result.ErrorCode);
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);
            }
        }
    }
}
