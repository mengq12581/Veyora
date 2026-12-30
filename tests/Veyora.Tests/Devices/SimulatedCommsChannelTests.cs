using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Veyora.Core;
using Veyora.Devices;
using Veyora.Devices.Comms;

namespace Veyora.Tests.Devices
{
    /// <summary>
    /// 模拟工站通信通道：预设应答、延迟、断线、读回篡改、写使能门限与取消语义。
    /// </summary>
    [TestClass]
    public sealed class SimulatedCommsChannelTests
    {
        [TestMethod]
        public void Config_DefaultsToWriteDisabled()
        {
            CommsChannelConfig config = new CommsChannelConfig("PLC", StationCommsRole.Plc, "192.168.0.10:5000");

            Assert.IsFalse(config.IsWriteEnabled);
            Assert.AreEqual(3000, config.ConnectTimeoutMs);
            Assert.AreEqual(1000, config.ReadWriteTimeoutMs);
            Assert.ThrowsException<ArgumentException>(() => new CommsChannelConfig("", StationCommsRole.Plc, "x"));
            Assert.ThrowsException<ArgumentException>(() => new CommsChannelConfig("PLC", StationCommsRole.Plc, " "));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CommsChannelConfig("PLC", StationCommsRole.Plc, "x", 0, 100));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => new CommsChannelConfig("PLC", StationCommsRole.Plc, "x", 100, 0));
        }

        [TestMethod]
        public async Task WriteDisabled_RejectsAllWritePathsWithoutRecording()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(false)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                channel.EnqueueResponse("READY");

                OperationResult send = await channel.SendAsync("A", CancellationToken.None);
                OperationResult<string> request = await channel.RequestResponseAsync("B", 500, CancellationToken.None);
                OperationResult verified = await channel.WriteVerifiedAsync("C", text => true, 500, CancellationToken.None);

                Assert.AreEqual(OperationFailureKind.DeviceFault, send.FailureKind);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, send.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, request.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.WriteDisabled, verified.ErrorCode);
                Assert.AreEqual(0, channel.SentPayloads.Count);
                Assert.AreEqual(1, channel.PendingResponseCount);

                // 读路径不受写使能门限影响。
                OperationResult<string> received = await channel.ReceiveLineAsync(200, CancellationToken.None);
                Assert.IsTrue(received.IsSuccess);
                Assert.AreEqual("READY", received.Value);
            }
        }

        [TestMethod]
        public async Task ReceiveLine_ReturnsQueuedResponsesInOrderAndTimesOutWhenEmpty()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(false)))
            {
                channel.EnqueueResponse("R1");
                channel.EnqueueResponses(new[] { "R2", "R3" });
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);

                OperationResult<string> first = await channel.ReceiveLineAsync(200, CancellationToken.None);
                OperationResult<string> second = await channel.ReceiveLineAsync(200, CancellationToken.None);
                OperationResult<string> third = await channel.ReceiveLineAsync(200, CancellationToken.None);
                OperationResult<string> empty = await channel.ReceiveLineAsync(40, CancellationToken.None);

                Assert.AreEqual("R1", first.Value);
                Assert.AreEqual("R2", second.Value);
                Assert.AreEqual("R3", third.Value);
                Assert.IsFalse(empty.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, empty.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, empty.ErrorCode);
                Assert.AreEqual(0, channel.PendingResponseCount);

                channel.EnqueueResponse("R4");
                OperationResult<string> afterTimeout = await channel.ReceiveLineAsync(200, CancellationToken.None);
                Assert.IsTrue(afterTimeout.IsSuccess);
                Assert.AreEqual("R4", afterTimeout.Value);
            }
        }

        [TestMethod]
        public async Task RequestResponse_RecordsPayloadAndReturnsQueuedResponse()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                channel.EnqueueResponse("OK");
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);

                OperationResult<string> response = await channel.RequestResponseAsync("SET 1", 300, CancellationToken.None);

                Assert.IsTrue(response.IsSuccess);
                Assert.AreEqual("OK", response.Value);
                Assert.AreEqual(1, channel.SentPayloads.Count);
                Assert.AreEqual("SET 1", channel.SentPayloads[0]);
                Assert.AreEqual(StationCommsRole.Plc, channel.Role);
                Assert.AreEqual("Ch-Plc", channel.ChannelName);
            }
        }

        [TestMethod]
        public async Task RequestResponse_EmptyQueueTimesOutAfterRecordingSingleSend()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                OperationResult<string> response = await channel.RequestResponseAsync("PING", 40, CancellationToken.None);

                Assert.IsFalse(response.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, response.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, response.ErrorCode);
                Assert.AreEqual(1, channel.SentPayloads.Count);
            }
        }

        [TestMethod]
        public async Task ResponseDelay_CancelReturnsUserCanceledPromptly()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                channel.EnqueueResponse("LATE");
                channel.ResponseDelayMs = 5000;
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    Stopwatch stopwatch = Stopwatch.StartNew();
                    Task<OperationResult<string>> pending = channel.ReceiveLineAsync(10000, cts.Token);
                    await Task.Delay(30);
                    cts.Cancel();
                    OperationResult<string> result = await pending;
                    stopwatch.Stop();

                    Assert.IsFalse(result.IsSuccess);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, result.FailureKind);
                    Assert.AreEqual("USER_CANCELED", result.ErrorCode);
                    Assert.IsTrue(stopwatch.ElapsedMilliseconds < 1000, "取消应立即返回，实际耗时 " + stopwatch.ElapsedMilliseconds + " ms");
                }
            }
        }

        [TestMethod]
        public async Task ResponseDelay_ExceedingTimeoutReturnsDeviceFaultTimeout()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                channel.EnqueueResponse("LATE");
                channel.ResponseDelayMs = 500;
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);

                OperationResult<string> result = await channel.ReceiveLineAsync(50, CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.Timeout, result.ErrorCode);
            }
        }

        [TestMethod]
        public async Task PreCanceledToken_ReturnsUserCanceledOnAllOperations()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                channel.EnqueueResponse("X");
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                using (CancellationTokenSource cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    OperationResult send = await channel.SendAsync("A", cts.Token);
                    OperationResult<string> receive = await channel.ReceiveLineAsync(500, cts.Token);
                    OperationResult<string> request = await channel.RequestResponseAsync("B", 500, cts.Token);
                    OperationResult verified = await channel.WriteVerifiedAsync("C", text => true, 500, cts.Token);

                    Assert.AreEqual(OperationFailureKind.UserCanceled, send.FailureKind);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, receive.FailureKind);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, request.FailureKind);
                    Assert.AreEqual(OperationFailureKind.UserCanceled, verified.FailureKind);
                    Assert.AreEqual(0, channel.SentPayloads.Count);
                    Assert.AreEqual(1, channel.PendingResponseCount);
                }
            }
        }

        [TestMethod]
        public async Task SimulateDisconnect_FailsOperationsUntilReconnect()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                Assert.AreEqual(DeviceConnectionState.Connected, channel.ConnectionState);

                channel.SimulateDisconnect();
                Assert.AreEqual(DeviceConnectionState.Disconnected, channel.ConnectionState);

                OperationResult send = await channel.SendAsync("A", CancellationToken.None);
                OperationResult<string> receive = await channel.ReceiveLineAsync(200, CancellationToken.None);
                OperationResult verified = await channel.WriteVerifiedAsync("C", text => true, 200, CancellationToken.None);
                Assert.AreEqual(CommsErrorCodes.NotConnected, send.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.NotConnected, receive.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.NotConnected, verified.ErrorCode);

                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                channel.EnqueueResponse("BACK");
                OperationResult<string> afterReconnect = await channel.ReceiveLineAsync(200, CancellationToken.None);
                Assert.IsTrue(afterReconnect.IsSuccess);
                Assert.AreEqual("BACK", afterReconnect.Value);
            }
        }

        [TestMethod]
        public async Task WriteVerified_EchoesPayloadAndSucceeds()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                string observed = null;
                int callCount = 0;

                OperationResult result = await channel.WriteVerifiedAsync(
                    "MOVE 1",
                    readback =>
                    {
                        callCount++;
                        observed = readback;
                        return readback == "MOVE 1";
                    },
                    500,
                    CancellationToken.None);

                Assert.IsTrue(result.IsSuccess);
                Assert.AreEqual("MOVE 1", observed);
                Assert.AreEqual(1, callCount);
                Assert.AreEqual(1, channel.SentPayloads.Count);
            }
        }

        [TestMethod]
        public async Task WriteVerified_TamperedReadbackFaultsAndNeverResends()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                channel.ReadbackTamperText = "MOVE 0";
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
                int callCount = 0;

                OperationResult result = await channel.WriteVerifiedAsync(
                    "MOVE 1",
                    readback =>
                    {
                        callCount++;
                        return readback == "MOVE 1";
                    },
                    500,
                    CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ReadbackMismatch, result.ErrorCode);
                Assert.AreEqual(1, callCount);
                Assert.AreEqual(1, channel.SentPayloads.Count, "读回不一致后绝不自动重发");
            }
        }

        [TestMethod]
        public async Task WriteVerified_VerifyCallbackThrows_ReturnsDeviceFaultWithSingleSend()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);

                OperationResult result = await channel.WriteVerifiedAsync(
                    "MOVE 1",
                    readback => { throw new InvalidOperationException("校验回调异常"); },
                    500,
                    CancellationToken.None);

                Assert.IsFalse(result.IsSuccess);
                Assert.AreEqual(OperationFailureKind.DeviceFault, result.FailureKind);
                Assert.AreEqual(CommsErrorCodes.ReadbackVerifyFailed, result.ErrorCode);
                Assert.AreEqual(1, channel.SentPayloads.Count);
            }
        }

        [TestMethod]
        public async Task InvalidPayloadAndTimeout_ReturnValidationErrors()
        {
            using (SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true)))
            {
                Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);

                OperationResult nullPayload = await channel.SendAsync(null, CancellationToken.None);
                OperationResult lineBreakPayload = await channel.SendAsync("A\nB", CancellationToken.None);
                OperationResult<string> emptyRequest = await channel.RequestResponseAsync("  ", 200, CancellationToken.None);
                OperationResult<string> zeroTimeout = await channel.ReceiveLineAsync(0, CancellationToken.None);
                OperationResult nullVerify = await channel.WriteVerifiedAsync("X", null, 200, CancellationToken.None);

                Assert.AreEqual(OperationFailureKind.ValidationError, nullPayload.FailureKind);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, nullPayload.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, lineBreakPayload.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidPayload, emptyRequest.ErrorCode);
                Assert.AreEqual(CommsErrorCodes.InvalidTimeout, zeroTimeout.ErrorCode);
                Assert.AreEqual(OperationFailureKind.ValidationError, nullVerify.FailureKind);
                Assert.AreEqual(0, channel.SentPayloads.Count);
            }
        }

        [TestMethod]
        public async Task Dispose_RejectsSubsequentOperations()
        {
            SimulatedStationCommsChannel channel = new SimulatedStationCommsChannel(CommsTestFactory.CreateConfig(true));
            Assert.IsTrue((await channel.ConnectAsync(CancellationToken.None)).IsSuccess);
            channel.Dispose();
            channel.Dispose();

            OperationResult send = await channel.SendAsync("A", CancellationToken.None);
            OperationResult<string> receive = await channel.ReceiveLineAsync(200, CancellationToken.None);
            Assert.AreEqual(OperationFailureKind.DeviceFault, send.FailureKind);
            Assert.AreEqual(CommsErrorCodes.Disposed, send.ErrorCode);
            Assert.AreEqual(CommsErrorCodes.Disposed, receive.ErrorCode);
        }
    }
}
