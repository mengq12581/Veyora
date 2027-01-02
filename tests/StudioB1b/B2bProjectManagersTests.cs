using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Newtonsoft.Json.Linq;

using Veyora.Flow;
using Veyora.Studio.Wpf.Managers;
using Veyora.Wpf.Common.Controls;

namespace Veyora.Studio.B1b.Tests
{
    /// <summary>
    /// B-2b 04-managers 定向测试：相机管理、通信配置（离线 studio.comms）、变量管理（含引用影响扫描器）
    /// 3 个纯 WPF <see cref="VeyoraDialogWindow"/> 弹窗与服务契约。
    /// 覆盖：草稿深拷贝、取消/X/Esc 零脏写、只读保护禁保存、未知扩展字段原位保留、
    /// 通道/相机/变量校验与首错定位、变量引用跨分支扫描与删除前显式确认、离线模式不触碰真实设备或端口。
    /// </summary>
    [TestClass, DoNotParallelize]
    public sealed class B2bProjectManagersTests
    {
        // ===================== 通信配置服务（StudioCommsConfigService） =====================

        [TestMethod]
        public void CommsConfigService_ReadWrite_RoundTrips_AndPreservesUnknownFieldsInPlace()
        {
            const string json = "{\n"
                + "  \"vendorMeta\": { \"owner\": \"qa\" },\n"
                + "  \"version\": 1,\n"
                + "  \"channels\": [\n"
                + "    {\n"
                + "      \"id\": \"plc_main\",\n"
                + "      \"vendorFlag\": true,\n"
                + "      \"name\": \"主控 PLC\",\n"
                + "      \"protocol\": \"TcpClient\",\n"
                + "      \"enabled\": false,\n"
                + "      \"host\": \"127.0.0.1\",\n"
                + "      \"port\": 502,\n"
                + "      \"serialPort\": \"COM1\",\n"
                + "      \"baudRate\": 115200,\n"
                + "      \"timeoutMs\": 3000,\n"
                + "      \"framing\": \"CrLf\",\n"
                + "      \"note\": \"\",\n"
                + "      \"vendorNested\": { \"k\": [1, 2] }\n"
                + "    }\n"
                + "  ],\n"
                + "  \"tailKey\": \"keep-tail\"\n"
                + "}";
            JObject original = JObject.Parse(json);
            JObject originalSnapshot = (JObject)original.DeepClone();

            StudioCommsDocument document = StudioCommsConfigService.Read(original);
            Assert.AreEqual(1, document.Channels.Count);
            CommsChannelConfig first = document.Channels[0];
            Assert.AreEqual("plc_main", first.Id);
            Assert.AreEqual("主控 PLC", first.Name);
            Assert.AreEqual("TcpClient", first.Protocol);
            Assert.IsFalse(first.Enabled);
            Assert.AreEqual("127.0.0.1", first.Host);
            Assert.AreEqual(502, first.Port);
            Assert.AreEqual("COM1", first.SerialPort);
            Assert.AreEqual(115200, first.BaudRate);
            Assert.AreEqual(3000, first.TimeoutMs);
            Assert.AreEqual("CrLf", first.Framing);
            Assert.AreEqual(string.Empty, first.Note);
            Assert.IsTrue(first.IsNetworkProtocol);
            Assert.IsFalse(first.IsSerialProtocol);

            // 修改草稿（绝不触碰原始对象）
            first.Name = "主控 PLC 改";
            first.Port = 503;
            first.Enabled = true;
            var added = new CommsChannelConfig
            {
                Id = "scanner_1",
                Name = "扫码枪",
                Protocol = "Serial",
                Enabled = false,
                Host = string.Empty,
                Port = 0,
                SerialPort = "COM3",
                BaudRate = 9600,
                TimeoutMs = 1500,
                Framing = "Lf",
                Note = "扫码"
            };
            document.Channels.Add(added);

            JObject written = StudioCommsConfigService.Write(document);
            Assert.AreEqual(1, written["version"].Value<int>());
            CollectionAssert.AreEqual(
                new[] { "vendorMeta", "version", "channels", "tailKey" },
                PropertyNames(written),
                "顶层属性顺序与未知键必须原位保留");
            Assert.AreEqual("qa", written["vendorMeta"]["owner"].Value<string>());
            Assert.AreEqual("keep-tail", written["tailKey"].Value<string>());

            JArray channels = (JArray)written["channels"];
            Assert.AreEqual(2, channels.Count);
            JObject firstWritten = (JObject)channels[0];
            CollectionAssert.AreEqual(
                new[]
                {
                    "id", "vendorFlag", "name", "protocol", "enabled", "host", "port", "serialPort",
                    "baudRate", "timeoutMs", "framing", "note", "vendorNested"
                },
                PropertyNames(firstWritten),
                "通道内未知扩展字段必须在原位置保留");
            Assert.AreEqual("plc_main", firstWritten["id"].Value<string>());
            Assert.IsTrue(firstWritten["vendorFlag"].Value<bool>());
            Assert.AreEqual("主控 PLC 改", firstWritten["name"].Value<string>());
            Assert.AreEqual("TcpClient", firstWritten["protocol"].Value<string>());
            Assert.IsTrue(firstWritten["enabled"].Value<bool>());
            Assert.AreEqual(503, firstWritten["port"].Value<int>());
            Assert.AreEqual(1, firstWritten["vendorNested"]["k"][0].Value<int>());
            Assert.AreEqual(2, firstWritten["vendorNested"]["k"][1].Value<int>());

            JObject secondWritten = (JObject)channels[1];
            CollectionAssert.AreEqual(
                new[]
                {
                    "id", "name", "protocol", "enabled", "host", "port", "serialPort",
                    "baudRate", "timeoutMs", "framing", "note"
                },
                PropertyNames(secondWritten),
                "新增通道按规范键序写出全部已知字段");
            Assert.AreEqual("scanner_1", secondWritten["id"].Value<string>());
            Assert.AreEqual("Serial", secondWritten["protocol"].Value<string>());
            Assert.AreEqual("COM3", secondWritten["serialPort"].Value<string>());
            Assert.AreEqual(9600, secondWritten["baudRate"].Value<int>());
            Assert.AreEqual(1500, secondWritten["timeoutMs"].Value<int>());

            // 原对象零脏写
            Assert.IsTrue(JToken.DeepEquals(originalSnapshot, original), "Read/Write 不得修改传入的原始扩展对象");

            // 空扩展与 null 扩展
            StudioCommsDocument emptyRead = StudioCommsConfigService.Read(null);
            Assert.AreEqual(0, emptyRead.Channels.Count);
            JObject emptyWritten = StudioCommsConfigService.Write(emptyRead);
            Assert.AreEqual(1, emptyWritten["version"].Value<int>());
            Assert.AreEqual(0, ((JArray)emptyWritten["channels"]).Count);

            // 非对象畸形通道条目原样保留在末尾
            JObject malformed = new JObject
            {
                ["version"] = 1,
                ["channels"] = new JArray(new JValue(123), new JObject { ["id"] = "ok", ["name"] = "OK", ["protocol"] = "PlcMock", ["timeoutMs"] = 100 })
            };
            StudioCommsDocument malformedDoc = StudioCommsConfigService.Read(malformed);
            Assert.AreEqual(1, malformedDoc.Channels.Count);
            Assert.AreEqual(1, malformedDoc.PreservedNonObjectEntries.Count);
            JObject malformedWritten = StudioCommsConfigService.Write(malformedDoc);
            JArray malformedChannels = (JArray)malformedWritten["channels"];
            Assert.AreEqual(2, malformedChannels.Count);
            Assert.AreEqual(JTokenType.Integer, malformedChannels[1].Type);
            Assert.AreEqual(123, malformedChannels[1].Value<int>());
        }

        [TestMethod]
        public void CommsConfigService_Validate_EnforcesAllChannelRules()
        {
            CommsChannelConfig validTcp = TcpChannel("plc_main", "主控 PLC", "TcpClient", "127.0.0.1", 502, 3000);
            Assert.AreEqual(0, ValidateSingle(validTcp).Count, "合法 TcpClient 应无校验问题");

            Assert.AreEqual("id", ExpectSingleIssue(EmptyIdChannel(), "通道 ID 不能为空"));
            Assert.AreEqual("id", ExpectSingleIssue(MakeChannel("", "名称", "PlcMock", 100), "通道 ID 不能为空"));

            StudioCommsDocument duplicateDoc = new StudioCommsDocument();
            duplicateDoc.Channels.Add(validTcp);
            duplicateDoc.Channels.Add(validTcp.Clone());
            IReadOnlyList<StudioCommsValidationIssue> duplicateIssues = StudioCommsConfigService.Validate(duplicateDoc);
            Assert.AreEqual(1, duplicateIssues.Count);
            Assert.AreEqual(1, duplicateIssues[0].ChannelIndex);
            Assert.AreEqual("id", duplicateIssues[0].FieldName);
            StringAssert.Contains(duplicateIssues[0].Message, "重复");

            Assert.AreEqual("name", ExpectSingleIssue(MakeChannel("c1", " ", "PlcMock", 100), "通道名称不能为空"));
            Assert.AreEqual("protocol", ExpectSingleIssue(MakeChannel("c1", "通道", "Http", 100), "协议不合法"));

            CommsChannelConfig missingHost = validTcp.Clone();
            missingHost.Host = " ";
            Assert.AreEqual("host", ExpectSingleIssue(missingHost, "host"));

            CommsChannelConfig lowPort = validTcp.Clone();
            lowPort.Port = 0;
            Assert.AreEqual("port", ExpectSingleIssue(lowPort, "1..65535"));

            CommsChannelConfig highPort = validTcp.Clone();
            highPort.Port = 65536;
            Assert.AreEqual("port", ExpectSingleIssue(highPort, "1..65535"));

            CommsChannelConfig modbus = MakeChannel("modbus_1", "Modbus 从站", "ModbusTcp", 500);
            modbus.Host = "192.168.1.20";
            modbus.Port = 1;
            Assert.AreEqual(0, ValidateSingle(modbus).Count, "ModbusTcp 端口下界 1 合法");

            CommsChannelConfig tcpServer = TcpChannel("srv_1", "服务端", "TcpServer", "0.0.0.0", 65535, 500);
            Assert.AreEqual(0, ValidateSingle(tcpServer).Count, "TcpServer 端口上界 65535 合法");

            CommsChannelConfig missingSerial = MakeChannel("serial_1", "串口", "Serial", 1000);
            missingSerial.BaudRate = 9600;
            Assert.AreEqual("serialPort", ExpectSingleIssue(missingSerial, "serialPort"));

            CommsChannelConfig zeroBaud = MakeChannel("serial_1", "串口", "Serial", 1000);
            zeroBaud.SerialPort = "COM1";
            zeroBaud.BaudRate = 0;
            Assert.AreEqual("baudRate", ExpectSingleIssue(zeroBaud, "baudRate"));

            CommsChannelConfig validSerial = MakeChannel("serial_1", "串口", "Serial", 1000);
            validSerial.SerialPort = "COM3";
            validSerial.BaudRate = 9600;
            Assert.AreEqual(0, ValidateSingle(validSerial).Count, "合法 Serial 应无校验问题");

            CommsChannelConfig zeroTimeout = MakeChannel("mock_1", "模拟", "PlcMock", 0);
            Assert.AreEqual("timeoutMs", ExpectSingleIssue(zeroTimeout, "timeoutMs"));

            CommsChannelConfig validMock = MakeChannel("mock_1", "模拟", "PlcMock", 100);
            Assert.AreEqual(0, ValidateSingle(validMock).Count, "合法 PlcMock 仅需 timeoutMs > 0");

            // 无效文档写出必须抛异常；合法串口文档写出正确字段
            var invalidDoc = new StudioCommsDocument();
            invalidDoc.Channels.Add(MakeChannel("c1", "通道", "Serial", 100));
            Assert.ThrowsException<InvalidOperationException>(() => StudioCommsConfigService.Write(invalidDoc));

            var validDoc = new StudioCommsDocument();
            validDoc.Channels.Add(validSerial);
            JObject written = StudioCommsConfigService.Write(validDoc);
            Assert.AreEqual("COM3", written["channels"][0]["serialPort"].Value<string>());
            Assert.AreEqual(9600, written["channels"][0]["baudRate"].Value<int>());

            // ValidateExtension 便捷入口
            JObject extension = new JObject
            {
                ["version"] = 1,
                ["channels"] = new JArray(new JObject { ["id"] = "c1", ["name"] = "通道", ["protocol"] = "TcpClient", ["host"] = "", ["port"] = 502, ["timeoutMs"] = 3000 })
            };
            IReadOnlyList<StudioCommsValidationIssue> extensionIssues = StudioCommsConfigService.ValidateExtension(extension);
            Assert.AreEqual(1, extensionIssues.Count);
            Assert.AreEqual("host", extensionIssues[0].FieldName);
        }

        // ===================== 变量引用扫描器（StudioVariableReferenceScanner） =====================

        [TestMethod]
        public void VariableReferenceScanner_FindsAllKinds_AcrossNestedBranches_WithoutMutation()
        {
            var thenAssign = new ProjectNode
            {
                Id = "n5",
                ToolTypeId = ToolTypeIds.Assign,
                Name = "分支赋值",
                Parameters = new JObject { ["target"] = "flagA", ["value"] = "$count" }
            };
            var loopCompute = new ProjectNode
            {
                Id = "n7",
                ToolTypeId = ToolTypeIds.DataCompute,
                Name = "循环计算",
                Parameters = new JObject { ["expression"] = "($result * 2) + $flagA", ["output"] = "summary" }
            };
            var loopNode = new LoopBlockNode
            {
                Id = "n6",
                Name = "循环块0",
                Parameters = new JObject(),
                Body = new List<ProjectNode> { loopCompute }
            };
            var conditionNode = new ConditionBlockNode
            {
                Id = "n4",
                Name = "条件分支0",
                Parameters = new JObject(),
                Then = new List<ProjectNode> { thenAssign },
                Else = new List<ProjectNode> { loopNode }
            };
            var nodes = new List<ProjectNode>
            {
                new ProjectNode
                {
                    Id = "n1",
                    ToolTypeId = ToolTypeIds.Assign,
                    Name = "计数赋值",
                    Parameters = new JObject { ["target"] = "count", ["value"] = "$limit" }
                },
                new ProjectNode
                {
                    Id = "n2",
                    ToolTypeId = ToolTypeIds.DataCompute,
                    Name = "结果计算",
                    Parameters = new JObject { ["expression"] = "Sqrt($count) + $limit", ["output"] = "result" }
                },
                new ProjectNode
                {
                    Id = "n3",
                    ToolTypeId = ToolTypeIds.Camera,
                    Name = "图像采集0",
                    Parameters = new JObject { ["mLikeDistCal"] = "$count", ["mNote"] = "'$count' + $count2" }
                },
                conditionNode
            };
            JArray before = new JArray();
            CollectParameterSnapshots(nodes, before);

            IReadOnlyList<VariableReferenceUsage> all = StudioVariableReferenceScanner.Scan(nodes);

            IReadOnlyList<VariableReferenceUsage> countUsages = StudioVariableReferenceScanner.ScanVariable(nodes, "count");
            Assert.AreEqual(4, countUsages.Count, "count 应命中 Assign.target、表达式、链接字段与嵌套分支字段");
            AssertUsage(countUsages, "计数赋值", "Parameters.target", "", VariableReferenceKind.AssignTarget, "count");
            AssertUsage(countUsages, "结果计算", "Parameters.expression", "", VariableReferenceKind.VariableToken, "$count");
            AssertUsage(countUsages, "图像采集0", "Parameters.mLikeDistCal", "", VariableReferenceKind.VariableToken, "$count");
            AssertUsage(countUsages, "分支赋值", "Parameters.value", "条件分支0.Then[0]", VariableReferenceKind.VariableToken, "$count");

            IReadOnlyList<VariableReferenceUsage> limitUsages = StudioVariableReferenceScanner.ScanVariable(nodes, "limit");
            Assert.AreEqual(2, limitUsages.Count);
            AssertUsage(limitUsages, "计数赋值", "Parameters.value", "", VariableReferenceKind.VariableToken, "$limit");
            AssertUsage(limitUsages, "结果计算", "Parameters.expression", "", VariableReferenceKind.VariableToken, "$limit");

            IReadOnlyList<VariableReferenceUsage> flagUsages = StudioVariableReferenceScanner.ScanVariable(nodes, "flagA");
            Assert.AreEqual(2, flagUsages.Count);
            AssertUsage(flagUsages, "分支赋值", "Parameters.target", "条件分支0.Then[0]", VariableReferenceKind.AssignTarget, "flagA");
            AssertUsage(flagUsages, "循环计算", "Parameters.expression", "条件分支0.Else[0]/循环块0.Body[0]", VariableReferenceKind.VariableToken, "$flagA");

            IReadOnlyList<VariableReferenceUsage> resultUsages = StudioVariableReferenceScanner.ScanVariable(nodes, "result");
            Assert.AreEqual(2, resultUsages.Count);
            AssertUsage(resultUsages, "结果计算", "Parameters.output", "", VariableReferenceKind.DataComputeOutput, "result");
            AssertUsage(resultUsages, "循环计算", "Parameters.expression", "条件分支0.Else[0]/循环块0.Body[0]", VariableReferenceKind.VariableToken, "$result");

            IReadOnlyList<VariableReferenceUsage> summaryUsages = StudioVariableReferenceScanner.ScanVariable(nodes, "summary");
            Assert.AreEqual(1, summaryUsages.Count);
            AssertUsage(summaryUsages, "循环计算", "Parameters.output", "条件分支0.Else[0]/循环块0.Body[0]", VariableReferenceKind.DataComputeOutput, "summary");

            IReadOnlyList<VariableReferenceUsage> count2Usages = StudioVariableReferenceScanner.ScanVariable(nodes, "count2");
            Assert.AreEqual(1, count2Usages.Count, "$count2 不得被误判为 count");
            AssertUsage(count2Usages, "图像采集0", "Parameters.mNote", "", VariableReferenceKind.VariableToken, "$count2");

            IReadOnlyList<string> lines = StudioVariableReferenceScanner.DescribeUsages(countUsages);
            Assert.AreEqual(4, lines.Count);
            StringAssert.Contains(lines[0], "计数赋值");
            StringAssert.Contains(lines[0], "Parameters.target");
            StringAssert.Contains(lines[1], "结果计算");
            StringAssert.Contains(lines[1], "Parameters.expression");

            // 扫描零副作用：节点参数一字未改
            JArray after = new JArray();
            CollectParameterSnapshots(nodes, after);
            Assert.IsTrue(JToken.DeepEquals(before, after), "引用扫描必须只读、零副作用");
            Assert.AreEqual(0, StudioVariableReferenceScanner.Scan(null).Count);
        }

        // ===================== 相机管理（CameraManagerViewModel） =====================

        [TestMethod]
        public void CameraManagerViewModel_DeepCopiesDraft_ValidatesAndPreservesUnknownSettings()
        {
            var sourceSettings = new JObject
            {
                ["cameraNo"] = "Cam0",
                ["index"] = 0,
                ["exposureUs"] = 12000.5,
                ["gainDb"] = 1.5,
                ["triggerMode"] = "Software",
                ["note"] = "原始备注",
                ["vendorKey"] = "keep",
                ["vendorNested"] = new JObject { ["a"] = 1 }
            };
            var source = new ProjectCameraConfig { Id = "cam_a", Kind = "GigE", Settings = sourceSettings };
            var request = new CameraManagerRequest(new[] { source });
            var viewModel = new CameraManagerViewModel(request);

            Assert.AreEqual(1, viewModel.Cameras.Count);
            Assert.AreEqual("cam_a", viewModel.SelectedCamera.Id);
            Assert.AreEqual("GigE", viewModel.SelectedCamera.Kind);
            Assert.AreEqual("Cam0", viewModel.SelectedCamera.CameraNo);
            Assert.AreEqual("0", viewModel.SelectedCamera.IndexText);
            Assert.AreEqual("12000.5", viewModel.SelectedCamera.ExposureUsText);
            Assert.AreEqual("1.5", viewModel.SelectedCamera.GainDbText);
            Assert.AreEqual("Software", viewModel.SelectedCamera.TriggerMode);
            Assert.AreEqual("原始备注", viewModel.SelectedCamera.Note);
            Assert.IsTrue(viewModel.IsEditorEnabled);

            viewModel.SelectedCamera.Note = "改后备注";
            viewModel.SelectedCamera.ExposureUsText = "8000";
            Assert.AreEqual("原始备注", source.Settings["note"].Value<string>(), "编辑草稿不得污染原始配置");
            Assert.AreEqual(12000.5, source.Settings["exposureUs"].Value<double>());

            CameraRowViewModel added = viewModel.AddCamera();
            Assert.IsNotNull(added);
            Assert.AreSame(added, viewModel.SelectedCamera);
            Assert.AreEqual("camera_2", added.Id);
            Assert.AreEqual("GigE", added.Kind);

            // 校验失败定位首错行，且不产生结果
            added.Id = "cam_a";
            IReadOnlyList<ProjectCameraConfig> invalidResult;
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            Assert.IsNull(invalidResult);
            Assert.AreSame(added, viewModel.SelectedCamera);
            StringAssert.Contains(viewModel.ErrorMessage, "重复");
            Assert.IsTrue(added.HasError);
            added.Id = "camera_2";

            added.ExposureUsText = "0";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "exposureUs");
            added.ExposureUsText = "NaN";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            added.ExposureUsText = "10000";

            added.GainDbText = "-1";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "gainDb");
            added.GainDbText = "2.5";

            added.IndexText = "-1";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "index");
            added.IndexText = "3";

            added.CameraNo = "Cam2";
            added.TriggerMode = "Hardware";
            added.Note = "新增相机";

            IReadOnlyList<ProjectCameraConfig> result;
            Assert.IsTrue(viewModel.TryBuildResult(out result));
            Assert.AreEqual(string.Empty, viewModel.ErrorMessage);
            Assert.AreEqual(2, result.Count);

            ProjectCameraConfig first = result[0];
            Assert.AreEqual("cam_a", first.Id);
            Assert.AreEqual("GigE", first.Kind);
            Assert.AreEqual("改后备注", first.Settings["note"].Value<string>());
            Assert.AreEqual(8000.0, first.Settings["exposureUs"].Value<double>());
            Assert.AreEqual("Cam0", first.Settings["cameraNo"].Value<string>());
            Assert.AreEqual(0, first.Settings["index"].Value<int>());
            Assert.AreEqual(1.5, first.Settings["gainDb"].Value<double>());
            Assert.AreEqual("Software", first.Settings["triggerMode"].Value<string>());
            Assert.AreEqual("keep", first.Settings["vendorKey"].Value<string>(), "未知历史键必须原位保留");
            Assert.AreEqual(1, first.Settings["vendorNested"]["a"].Value<int>());

            ProjectCameraConfig second = result[1];
            Assert.AreEqual("camera_2", second.Id);
            Assert.AreEqual("GigE", second.Kind);
            Assert.IsNotNull(second.Settings);
            Assert.AreEqual("Cam2", second.Settings["cameraNo"].Value<string>());
            Assert.AreEqual(3, second.Settings["index"].Value<int>());
            Assert.AreEqual(10000.0, second.Settings["exposureUs"].Value<double>());
            Assert.AreEqual(2.5, second.Settings["gainDb"].Value<double>());
            Assert.AreEqual("Hardware", second.Settings["triggerMode"].Value<string>());
            Assert.AreEqual("新增相机", second.Settings["note"].Value<string>());

            // 返回的配置是深拷贝：改写结果不影响草稿与原件
            first.Settings["note"] = "mutated-result";
            Assert.AreEqual("改后备注", viewModel.Cameras[0].Note);
            Assert.AreEqual("原始备注", source.Settings["note"].Value<string>());

            // 删除选中行
            viewModel.SelectedCamera = added;
            Assert.IsTrue(viewModel.RemoveCameraCommand.CanExecute(null));
            viewModel.RemoveCameraCommand.Execute(null);
            Assert.AreEqual(1, viewModel.Cameras.Count);
            Assert.AreEqual(result[0].Id, viewModel.SelectedCamera.Id);
        }

        [TestMethod]
        public void CameraManagerViewModel_UntouchedLegacyConfig_DoesNotAddMissingKnownKeys()
        {
            var legacy = new ProjectCameraConfig
            {
                Id = "legacy_cam",
                Kind = null,
                Settings = new JObject { ["cameraNo"] = "Cam9", ["vendorOnly"] = "x" }
            };
            var viewModel = new CameraManagerViewModel(new CameraManagerRequest(new[] { legacy }));
            viewModel.SelectedCamera.Id = "legacy_cam";
            viewModel.SelectedCamera.Note = "只改了备注";

            IReadOnlyList<ProjectCameraConfig> result;
            Assert.IsTrue(viewModel.TryBuildResult(out result));
            JObject settings = result[0].Settings;
            CollectionAssert.AreEqual(
                new[] { "cameraNo", "vendorOnly", "note" },
                PropertyNames(settings),
                "未触碰且原本缺失的可选键不得凭空补写，仅写回本次改动字段");
            Assert.AreEqual("Cam9", settings["cameraNo"].Value<string>());
            Assert.AreEqual("x", settings["vendorOnly"].Value<string>());
            Assert.AreEqual("只改了备注", settings["note"].Value<string>());
            Assert.IsNull(result[0].Kind, "未修改且原本为 null 的 Kind 必须保持 null");
            Assert.AreEqual("legacy_cam", legacy.Id);
            Assert.AreEqual(2, legacy.Settings.Count, "原始对象零脏写");
        }

        [TestMethod]
        public void CameraManagerViewModel_LegacyNullSettings_InitializesAndPersistsEditedField_AndUntouchedStaysNull()
        {
            var legacyNull = new ProjectCameraConfig
            {
                Id = "cam_null_settings",
                Kind = "GigE",
                Settings = null
            };

            // 1) 未编辑任何 Settings 字段时保持 Settings == null。
            var untouchedVm = new CameraManagerViewModel(new CameraManagerRequest(new[] { legacyNull }));
            IReadOnlyList<ProjectCameraConfig> untouchedResult;
            Assert.IsTrue(untouchedVm.TryBuildResult(out untouchedResult));
            Assert.IsNull(untouchedResult[0].Settings, "未改动任何设置字段时，原 null Settings 应保持 null");

            // 2) 编辑 exposureUs 后应自动初始化 Settings 且仅写入本次改动字段，不静默丢失修改。
            var editedVm = new CameraManagerViewModel(new CameraManagerRequest(new[] { legacyNull }));
            editedVm.SelectedCamera.ExposureUsText = "15000";
            IReadOnlyList<ProjectCameraConfig> editedResult;
            Assert.IsTrue(editedVm.TryBuildResult(out editedResult));
            Assert.IsNotNull(editedResult[0].Settings, "编辑空 Settings 相机项后必须初始化 Settings 对象");
            CollectionAssert.AreEqual(
                new[] { "exposureUs" },
                PropertyNames(editedResult[0].Settings),
                "仅应写入本次改动的字段，不凭空补写未触碰键");
            Assert.AreEqual(15000.0, editedResult[0].Settings["exposureUs"].Value<double>(), 1e-6);
            Assert.IsNull(legacyNull.Settings, "原始配置对象必须零脏写");
        }

        [TestMethod]
        public void CameraManagerViewModel_ReadOnly_DisablesEditingAndRejectsSave()
        {
            var source = new ProjectCameraConfig
            {
                Id = "cam_a",
                Kind = "GigE",
                Settings = new JObject { ["note"] = "orig" }
            };
            var viewModel = new CameraManagerViewModel(new CameraManagerRequest(new[] { source }, true));

            Assert.IsTrue(viewModel.IsReadOnly);
            Assert.IsFalse(viewModel.IsEditable);
            Assert.IsFalse(viewModel.IsEditorEnabled);
            Assert.AreEqual(CameraManagerViewModel.ReadOnlyNotice, viewModel.NoticeText);
            Assert.IsFalse(viewModel.AddCameraCommand.CanExecute(null), "只读保护下新增必须禁用");
            Assert.IsFalse(viewModel.RemoveCameraCommand.CanExecute(null), "只读保护下删除必须禁用");
            Assert.IsNull(viewModel.AddCamera());
            StringAssert.Contains(viewModel.ErrorMessage, "只读");

            IReadOnlyList<ProjectCameraConfig> result;
            Assert.IsFalse(viewModel.TryBuildResult(out result));
            Assert.IsNull(result);
            Assert.AreEqual(CameraManagerViewModel.ReadOnlyRejectedMessage, viewModel.ErrorMessage);
            Assert.AreEqual("orig", source.Settings["note"].Value<string>());
        }

        [TestMethod]
        public void CameraManagerDialog_ConfirmValidation_CancelAndReadOnly()
        {
            StudioStaHelper.Run(() =>
            {
                var source = new ProjectCameraConfig
                {
                    Id = "cam_1",
                    Kind = "GigE",
                    Settings = new JObject { ["note"] = "orig" }
                };
                var request = new CameraManagerRequest(new[] { source });

                // 1) 取消零脏写
                var cancelDialog = new CameraManagerDialog(request);
                Assert.IsInstanceOfType(cancelDialog, typeof(VeyoraDialogWindow));
                Assert.AreEqual("相机管理", cancelDialog.Title);
                Assert.IsFalse(cancelDialog.Accepted);
                Assert.IsNull(cancelDialog.ResultCameras);
                cancelDialog.ViewModel.SelectedCamera.Id = "renamed";
                cancelDialog.ViewModel.SelectedCamera.Note = "changed";
                cancelDialog.Show();
                try
                {
                    cancelDialog.Cancel();
                    Assert.IsFalse(cancelDialog.IsVisible, "取消应立即关闭弹窗");
                }
                finally
                {
                    if (cancelDialog.IsVisible)
                    {
                        cancelDialog.Close();
                    }
                }

                Assert.IsFalse(cancelDialog.Accepted);
                Assert.IsNull(cancelDialog.ResultCameras);
                Assert.AreEqual("cam_1", source.Id);
                Assert.AreEqual("orig", source.Settings["note"].Value<string>());

                // 2) 校验失败不关闭并定位首错行；修正后确认返回结果
                var dialog = new CameraManagerDialog(request);
                dialog.ViewModel.SelectedCamera.Id = "";
                dialog.Show();
                try
                {
                    dialog.Confirm();
                    Assert.IsTrue(dialog.IsVisible, "校验失败时弹窗不得关闭");
                    Assert.IsFalse(dialog.Accepted);
                    Assert.IsNull(dialog.ResultCameras);
                    Assert.IsFalse(string.IsNullOrEmpty(dialog.ViewModel.ErrorMessage));
                    Assert.IsTrue(dialog.ViewModel.SelectedCamera.HasError);

                    dialog.ViewModel.SelectedCamera.Id = "cam_ok";
                    dialog.ViewModel.SelectedCamera.Note = "updated";
                    dialog.Confirm();
                    Assert.IsFalse(dialog.IsVisible, "校验通过后确认应关闭弹窗");
                    Assert.IsTrue(dialog.Accepted);
                    Assert.IsNotNull(dialog.ResultCameras);
                    Assert.AreEqual(1, dialog.ResultCameras.Count);
                    Assert.AreEqual("cam_ok", dialog.ResultCameras[0].Id);
                    Assert.AreEqual("updated", dialog.ResultCameras[0].Settings["note"].Value<string>());
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }

                // 3) 只读保护：确定按钮禁用、命令禁用、确认不关闭且不输出结果
                var readOnlyDialog = new CameraManagerDialog(new CameraManagerRequest(new[] { source }, true));
                readOnlyDialog.Show();
                try
                {
                    readOnlyDialog.ApplyTemplate();
                    Button confirmButton = readOnlyDialog.Template.FindName("ConfirmButton", readOnlyDialog) as Button;
                    Assert.IsNotNull(confirmButton, "模板中应存在 ConfirmButton");
                    Assert.IsFalse(confirmButton.IsEnabled, "只读保护下确定保存按钮必须禁用");
                    Assert.AreEqual("关闭", readOnlyDialog.CancelText);
                    Assert.IsFalse(readOnlyDialog.ViewModel.IsEditorEnabled);
                    Assert.IsFalse(readOnlyDialog.ViewModel.AddCameraCommand.CanExecute(null));
                    Assert.IsFalse(readOnlyDialog.ViewModel.RemoveCameraCommand.CanExecute(null));

                    readOnlyDialog.Confirm();
                    Assert.IsTrue(readOnlyDialog.IsVisible, "只读保护下确认保存不得关闭弹窗");
                    Assert.IsFalse(readOnlyDialog.Accepted);
                    Assert.IsNull(readOnlyDialog.ResultCameras);
                    StringAssert.Contains(readOnlyDialog.ViewModel.ErrorMessage, "只读");
                }
                finally
                {
                    if (readOnlyDialog.IsVisible)
                    {
                        readOnlyDialog.Close();
                    }
                }

                readOnlyDialog.Cancel();
                Assert.IsFalse(readOnlyDialog.Accepted);
                Assert.IsNull(readOnlyDialog.ResultCameras);
            });
        }

        // ===================== 通信配置弹窗（CommsManagerViewModel / Dialog） =====================

        [TestMethod]
        public void CommsManagerViewModel_OfflineDraft_ValidationAndRoundTrip()
        {
            JObject original = BuildSampleCommsExtension();
            JObject originalSnapshot = (JObject)original.DeepClone();
            var viewModel = new CommsManagerViewModel(new CommsManagerRequest(original));

            Assert.IsTrue(viewModel.OfflineBannerText.Contains("离线配置模式"));
            Assert.IsTrue(viewModel.OfflineBannerText.Contains("不连接真实设备或打开端口"));
            Assert.AreEqual(CommsManagerViewModel.OfflineModeBanner, viewModel.OfflineBannerText);
            Assert.AreEqual(2, viewModel.Channels.Count);
            Assert.AreEqual("plc_main", viewModel.SelectedChannel.Id);
            Assert.AreEqual("plc_main", viewModel.Channels[0].Id);
            Assert.AreEqual("502", viewModel.Channels[0].PortText);
            Assert.IsTrue(viewModel.SelectedChannel.IsNetworkProtocol);
            Assert.AreEqual("serial_1", viewModel.Channels[1].Id);
            Assert.IsTrue(viewModel.Channels[1].IsSerialProtocol);

            viewModel.Channels[0].Name = "主控 PLC 改";
            viewModel.Channels[0].PortText = "503";
            viewModel.Channels[0].Enabled = true;

            CommsChannelRowViewModel added = viewModel.AddChannel();
            Assert.IsNotNull(added);
            Assert.AreSame(added, viewModel.SelectedChannel);
            Assert.AreEqual("channel_3", added.Id);
            Assert.AreEqual("TcpClient", added.Protocol);

            // 校验失败：定位首错行并阻止提交
            added.Host = "";
            JObject invalidResult;
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            Assert.IsNull(invalidResult);
            Assert.AreSame(added, viewModel.SelectedChannel);
            StringAssert.Contains(viewModel.ErrorMessage, "host");
            Assert.IsTrue(added.HasError);

            added.Host = "10.0.0.5";
            added.PortText = "0";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "port");
            added.PortText = "70000";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            added.PortText = "abc";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            added.PortText = "1500";

            added.TimeoutMsText = "0";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "timeoutMs");
            added.TimeoutMsText = "2500";

            added.Protocol = "Serial";
            Assert.IsFalse(added.IsNetworkProtocol);
            Assert.IsTrue(added.IsSerialProtocol);
            added.SerialPort = "";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "serialPort");
            added.SerialPort = "COM2";
            added.BaudRateText = "0";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "baudRate");
            added.BaudRateText = "abc";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            added.BaudRateText = "9600";

            added.Id = "plc_main";
            Assert.IsFalse(viewModel.TryBuildResult(out invalidResult));
            StringAssert.Contains(added.ErrorText, "重复");
            added.Id = "channel_3";
            added.Name = "新增串口";

            JObject written;
            Assert.IsTrue(viewModel.TryBuildResult(out written));
            Assert.AreEqual(string.Empty, viewModel.ErrorMessage);
            Assert.AreEqual(1, written["version"].Value<int>());
            CollectionAssert.AreEqual(
                new[] { "vendorMeta", "channels", "version", "tailKey" },
                PropertyNames(written),
                "顶层未知扩展字段与顺序原位保留");
            Assert.AreEqual("qa", written["vendorMeta"]["owner"].Value<string>());
            Assert.AreEqual("keep-tail", written["tailKey"].Value<string>());

            JArray channels = (JArray)written["channels"];
            Assert.AreEqual(3, channels.Count);
            JObject first = (JObject)channels[0];
            Assert.AreEqual("plc_main", first["id"].Value<string>());
            Assert.AreEqual("主控 PLC 改", first["name"].Value<string>());
            Assert.AreEqual(503, first["port"].Value<int>());
            Assert.IsTrue(first["enabled"].Value<bool>());
            Assert.IsTrue(first["vendorFlag"].Value<bool>(), "通道内未知字段必须原位保留");
            CollectionAssert.AreEqual(
                new[]
                {
                    "id", "vendorFlag", "name", "protocol", "enabled", "host", "port", "serialPort",
                    "baudRate", "timeoutMs", "framing", "note"
                },
                PropertyNames(first));

            JObject last = (JObject)channels[2];
            Assert.AreEqual("channel_3", last["id"].Value<string>());
            Assert.AreEqual("新增串口", last["name"].Value<string>());
            Assert.AreEqual("Serial", last["protocol"].Value<string>());
            Assert.AreEqual("COM2", last["serialPort"].Value<string>());
            Assert.AreEqual(9600, last["baudRate"].Value<int>());
            Assert.AreEqual(2500, last["timeoutMs"].Value<int>());

            // 原始扩展对象零脏写
            Assert.IsTrue(JToken.DeepEquals(originalSnapshot, original), "编辑草稿不得污染原始扩展对象");
        }

        [TestMethod]
        public void CommsManagerViewModel_ReadOnly_DisablesEditingAndRejectsSave()
        {
            JObject original = BuildSampleCommsExtension();
            JObject snapshot = (JObject)original.DeepClone();
            var viewModel = new CommsManagerViewModel(new CommsManagerRequest(original, true));

            Assert.IsTrue(viewModel.IsReadOnly);
            Assert.IsFalse(viewModel.IsEditorEnabled);
            Assert.AreEqual(CommsManagerViewModel.ReadOnlyNotice, viewModel.NoticeText);
            Assert.IsFalse(viewModel.AddChannelCommand.CanExecute(null));
            Assert.IsFalse(viewModel.RemoveChannelCommand.CanExecute(null));
            Assert.IsNull(viewModel.AddChannel());
            StringAssert.Contains(viewModel.ErrorMessage, "只读");

            JObject result;
            Assert.IsFalse(viewModel.TryBuildResult(out result));
            Assert.IsNull(result);
            Assert.AreEqual(CommsManagerViewModel.ReadOnlyRejectedMessage, viewModel.ErrorMessage);
            Assert.IsTrue(JToken.DeepEquals(snapshot, original));
        }

        [TestMethod]
        public void CommsManagerDialog_OfflineBanner_ValidationReject_CancelAndReadOnly()
        {
            StudioStaHelper.Run(() =>
            {
                JObject original = BuildSampleCommsExtension();
                JObject snapshot = (JObject)original.DeepClone();

                // 1) 离线横幅可见 + 取消零脏写
                var cancelDialog = new CommsManagerDialog(new CommsManagerRequest(original));
                Assert.IsInstanceOfType(cancelDialog, typeof(VeyoraDialogWindow));
                Assert.AreEqual("通信配置（离线）", cancelDialog.Title);
                Assert.IsFalse(cancelDialog.ViewModel.IsReadOnly);
                cancelDialog.ViewModel.SelectedChannel.Name = "临时改动";
                cancelDialog.Show();
                try
                {
                    Assert.IsTrue(
                        ContainsText(cancelDialog, CommsManagerViewModel.OfflineModeBanner),
                        "弹窗必须明确标注离线配置模式横幅");
                    cancelDialog.Cancel();
                    Assert.IsFalse(cancelDialog.IsVisible);
                }
                finally
                {
                    if (cancelDialog.IsVisible)
                    {
                        cancelDialog.Close();
                    }
                }

                Assert.IsFalse(cancelDialog.Accepted);
                Assert.IsNull(cancelDialog.ResultExtension);
                Assert.IsTrue(JToken.DeepEquals(snapshot, original));

                // 2) 校验失败不关闭，修正后确认返回扩展对象
                var dialog = new CommsManagerDialog(new CommsManagerRequest(original));
                dialog.ViewModel.SelectedChannel.Host = "";
                dialog.Show();
                try
                {
                    dialog.Confirm();
                    Assert.IsTrue(dialog.IsVisible, "校验失败时弹窗不得关闭");
                    Assert.IsFalse(dialog.Accepted);
                    Assert.IsNull(dialog.ResultExtension);
                    Assert.IsFalse(string.IsNullOrEmpty(dialog.ViewModel.ErrorMessage));
                    Assert.IsTrue(dialog.ViewModel.SelectedChannel.HasError);

                    dialog.ViewModel.SelectedChannel.Host = "127.0.0.9";
                    dialog.Confirm();
                    Assert.IsFalse(dialog.IsVisible);
                    Assert.IsTrue(dialog.Accepted);
                    Assert.IsNotNull(dialog.ResultExtension);
                    Assert.AreEqual(1, dialog.ResultExtension["version"].Value<int>());
                    Assert.AreEqual("127.0.0.9", dialog.ResultExtension["channels"][0]["host"].Value<string>());
                    Assert.AreEqual("qa", dialog.ResultExtension["vendorMeta"]["owner"].Value<string>());
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }

                // 3) 只读保护：确定按钮禁用、命令禁用、确认不关闭
                var readOnlyDialog = new CommsManagerDialog(new CommsManagerRequest(original, true));
                readOnlyDialog.Show();
                try
                {
                    readOnlyDialog.ApplyTemplate();
                    Button confirmButton = readOnlyDialog.Template.FindName("ConfirmButton", readOnlyDialog) as Button;
                    Assert.IsNotNull(confirmButton);
                    Assert.IsFalse(confirmButton.IsEnabled, "只读保护下确定保存按钮必须禁用");
                    Assert.AreEqual("关闭", readOnlyDialog.CancelText);
                    Assert.IsFalse(readOnlyDialog.ViewModel.IsEditorEnabled);
                    Assert.IsFalse(readOnlyDialog.ViewModel.AddChannelCommand.CanExecute(null));
                    Assert.IsFalse(readOnlyDialog.ViewModel.RemoveChannelCommand.CanExecute(null));

                    readOnlyDialog.Confirm();
                    Assert.IsTrue(readOnlyDialog.IsVisible);
                    Assert.IsFalse(readOnlyDialog.Accepted);
                    Assert.IsNull(readOnlyDialog.ResultExtension);
                    StringAssert.Contains(readOnlyDialog.ViewModel.ErrorMessage, "只读");
                }
                finally
                {
                    if (readOnlyDialog.IsVisible)
                    {
                        readOnlyDialog.Close();
                    }
                }

                readOnlyDialog.Cancel();
                Assert.IsFalse(readOnlyDialog.Accepted);
                Assert.IsNull(readOnlyDialog.ResultExtension);
            });
        }

        // ===================== 变量管理（VariableManagerViewModel / Dialog） =====================

        [TestMethod]
        public void VariableManagerViewModel_Validation_ReferencesAndDeleteConfirmation()
        {
            VariableTable table = BuildSampleVariableTable();
            List<ProjectNode> nodes = BuildSampleVariableNodes();
            JArray beforeNodes = new JArray();
            CollectParameterSnapshots(nodes, beforeNodes);
            var request = new VariableManagerRequest("定位流程", table, nodes);
            var viewModel = new VariableManagerViewModel(request);

            Assert.AreEqual("定位流程", viewModel.FlowName);
            Assert.AreEqual(4, viewModel.Variables.Count);
            CollectionAssert.AreEqual(
                new[] { "count", "done", "retry", "title" },
                VariableNames(viewModel.Variables),
                "统一列表按变量名 Ordinal 排序");

            VariableRowViewModel countRow = FindRow(viewModel, "count");
            VariableRowViewModel retryRow = FindRow(viewModel, "retry");
            Assert.AreEqual(2, countRow.ReferenceCount);
            Assert.IsTrue(countRow.IsReferenced);
            Assert.AreEqual("引用 2 处", countRow.ReferenceBadgeText);
            Assert.AreEqual(2, countRow.References.Count);
            StringAssert.Contains(countRow.ReferenceLines[0], "赋值0");
            StringAssert.Contains(countRow.ReferenceLines[0], "Parameters.target");
            StringAssert.Contains(countRow.ReferenceLines[1], "计算0");
            StringAssert.Contains(countRow.ReferenceLines[1], "Parameters.expression");
            Assert.AreEqual(0, retryRow.ReferenceCount);
            Assert.IsFalse(retryRow.IsReferenced);
            Assert.AreEqual("未引用", retryRow.ReferenceBadgeText);
            StringAssert.Contains(viewModel.ListSummaryText, "共 4 个变量");

            VariableRowViewModel titleRow = FindRow(viewModel, "title");
            Assert.AreEqual(2, titleRow.ReferenceCount, "title 同时被 DataCompute.output 与条件参数引用");
            Assert.AreEqual(0, FindRow(viewModel, "done").ReferenceCount);

            // 改名后引用徽标即时刷新
            titleRow.Name = "amount";
            Assert.AreEqual(0, titleRow.ReferenceCount, "改名为未被引用的名字后引用数应为 0");
            titleRow.Name = "title";
            Assert.AreEqual(2, titleRow.ReferenceCount);

            // 1) 删除已被引用变量：先展示引用清单并要求确认
            viewModel.SelectedVariable = countRow;
            Assert.IsFalse(viewModel.RequestRemoveSelectedVariable());
            Assert.IsTrue(viewModel.IsDeleteConfirmVisible);
            Assert.IsFalse(viewModel.IsEditorEnabled);
            Assert.IsTrue(viewModel.Variables.Contains(countRow), "确认前不得移除变量");
            StringAssert.Contains(viewModel.PendingDeleteTitle, "count");
            StringAssert.Contains(viewModel.PendingDeleteTitle, "2");
            StringAssert.Contains(viewModel.PendingDeleteMessage, "不会改写任何节点参数");
            Assert.AreEqual(2, viewModel.PendingDeleteLines.Count);
            StringAssert.Contains(viewModel.PendingDeleteLines[0], "赋值0");
            StringAssert.Contains(viewModel.PendingDeleteLines[0], "Parameters.target");
            StringAssert.Contains(viewModel.PendingDeleteLines[1], "计算0");
            StringAssert.Contains(viewModel.PendingDeleteLines[1], "Parameters.expression");
            Assert.IsFalse(viewModel.RemoveVariableCommand.CanExecute(null), "待确认期间禁用再次删除");
            Assert.IsFalse(viewModel.AddVariableCommand.CanExecute(null), "待确认期间禁用新增");

            VariableTableSnapshot blockedSnapshot;
            Assert.IsFalse(viewModel.TryBuildResult(out blockedSnapshot), "待确认期间不得提交");
            Assert.IsNull(blockedSnapshot);
            Assert.AreEqual(VariableManagerViewModel.PendingDeleteBlockMessage, viewModel.ErrorMessage);

            // 取消保留变量
            viewModel.CancelPendingDeleteCommand.Execute(null);
            Assert.IsFalse(viewModel.IsDeleteConfirmVisible);
            Assert.IsTrue(viewModel.Variables.Contains(countRow));
            Assert.IsTrue(viewModel.IsEditorEnabled);

            // 再次删除并确认：仅删除定义，节点参数零改动
            viewModel.RemoveVariableCommand.Execute(null);
            Assert.IsTrue(viewModel.IsDeleteConfirmVisible);
            viewModel.ConfirmPendingDeleteCommand.Execute(null);
            Assert.IsFalse(viewModel.IsDeleteConfirmVisible);
            Assert.IsFalse(viewModel.Variables.Contains(countRow));
            Assert.AreEqual(3, viewModel.Variables.Count);
            JArray midNodes = new JArray();
            CollectParameterSnapshots(nodes, midNodes);
            Assert.IsTrue(JToken.DeepEquals(beforeNodes, midNodes), "确认删除变量不得改写任何节点参数");

            // 2) 未引用变量直接删除，无需确认
            viewModel.SelectedVariable = retryRow;
            viewModel.RemoveVariableCommand.Execute(null);
            Assert.IsFalse(viewModel.IsDeleteConfirmVisible);
            Assert.IsFalse(viewModel.Variables.Contains(retryRow));
            Assert.AreEqual(2, viewModel.Variables.Count);

            // 3) 新增变量与全量校验
            VariableRowViewModel added = viewModel.AddVariable();
            Assert.IsNotNull(added);
            Assert.AreSame(added, viewModel.SelectedVariable);
            Assert.AreEqual("var_3", added.Name);
            Assert.AreEqual(VariableValueKind.Number, added.Kind);

            VariableTableSnapshot snapshot;
            added.Name = "";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "不能为空");
            added.Name = "1abc";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "首字符");
            added.Name = "a b";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "空白");
            added.Name = "a$b";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            added.Name = "a:b";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            added.Name = "a@b";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));

            added.Name = "title";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            Assert.AreSame(added, viewModel.SelectedVariable);
            StringAssert.Contains(added.ErrorText, "重复");
            StringAssert.Contains(viewModel.ErrorMessage, "无法保存变量表");

            added.Name = "中文变量_1";
            added.DefaultValueText = "abc";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "Number");
            added.DefaultValueText = "NaN";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            added.DefaultValueText = "Infinity";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));

            added.SelectedType = VariableTypeOption.FromKind(VariableValueKind.Integer);
            added.DefaultValueText = "1.5";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "Integer");
            added.DefaultValueText = "999999999999999999999999";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            added.DefaultValueText = "42";

            added.SelectedType = VariableTypeOption.FromKind(VariableValueKind.Flag);
            added.DefaultValueText = "yes";
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            StringAssert.Contains(added.ErrorText, "true");
            added.DefaultValueText = "FALSE";

            Assert.IsTrue(viewModel.TryBuildResult(out snapshot));
            Assert.AreEqual(string.Empty, viewModel.ErrorMessage);
            Assert.IsNotNull(snapshot);
            Assert.AreEqual(3, snapshot.Count);
            Assert.IsTrue(snapshot.Flags.ContainsKey("中文变量_1"));
            Assert.IsFalse(snapshot.Flags["中文变量_1"]);
            Assert.IsTrue(snapshot.Flags.ContainsKey("done"));
            Assert.IsFalse(snapshot.Flags["done"]);
            Assert.AreEqual("hello", snapshot.Text["title"]);
            Assert.AreEqual(0, snapshot.Numbers.Count);
            Assert.AreEqual(0, snapshot.Integers.Count);

            // 输出快照独立，原始变量表零脏写
            Assert.AreEqual(1.5, table.Numbers["count"]);
            Assert.AreEqual(3L, table.Integers["retry"]);
            Assert.AreEqual(false, table.Flags["done"]);
            Assert.AreEqual("hello", table.Text["title"]);
            Assert.AreEqual(4, table.Numbers.Count + table.Integers.Count + table.Flags.Count + table.Text.Count);

            VariableTable roundTrip = snapshot.ToVariableTable();
            Assert.AreEqual(2, roundTrip.Flags.Count);
            Assert.IsTrue(roundTrip.Flags.ContainsKey("done"));
            Assert.IsTrue(roundTrip.Flags.ContainsKey("中文变量_1"));
            Assert.AreEqual("hello", roundTrip.Text["title"]);
            VariableTableSnapshot copied = VariableTableSnapshot.FromTable(roundTrip);
            Assert.AreEqual(3, copied.Count);
        }

        [TestMethod]
        public void VariableManagerViewModel_ReadOnly_DisablesEditingAndRejectsSave()
        {
            VariableTable table = BuildSampleVariableTable();
            List<ProjectNode> nodes = BuildSampleVariableNodes();
            var viewModel = new VariableManagerViewModel(new VariableManagerRequest("定位流程", table, nodes, true));

            Assert.IsTrue(viewModel.IsReadOnly);
            Assert.IsFalse(viewModel.IsEditorEnabled);
            Assert.AreEqual(VariableManagerViewModel.ReadOnlyNotice, viewModel.NoticeText);
            Assert.IsFalse(viewModel.AddVariableCommand.CanExecute(null));
            Assert.IsFalse(viewModel.RemoveVariableCommand.CanExecute(null));
            Assert.IsNull(viewModel.AddVariable());
            Assert.IsFalse(viewModel.RequestRemoveSelectedVariable());
            StringAssert.Contains(viewModel.ErrorMessage, "只读");

            VariableTableSnapshot snapshot;
            Assert.IsFalse(viewModel.TryBuildResult(out snapshot));
            Assert.IsNull(snapshot);
            Assert.AreEqual(VariableManagerViewModel.ReadOnlyRejectedMessage, viewModel.ErrorMessage);
            Assert.AreEqual(4, table.Numbers.Count + table.Integers.Count + table.Flags.Count + table.Text.Count);
        }

        [TestMethod]
        public void VariableManagerDialog_OverlayConfirm_ValidationReject_CancelAndReadOnly()
        {
            StudioStaHelper.Run(() =>
            {
                VariableTable table = BuildSampleVariableTable();
                List<ProjectNode> nodes = BuildSampleVariableNodes();
                JArray nodeSnapshot = new JArray();
                CollectParameterSnapshots(nodes, nodeSnapshot);

                // 1) 引用变量删除确认面板显隐 + 取消保留
                var dialog = new VariableManagerDialog(new VariableManagerRequest("定位流程", table, nodes));
                Assert.IsInstanceOfType(dialog, typeof(VeyoraDialogWindow));
                Assert.AreEqual("变量管理", dialog.Title);
                Assert.IsFalse(dialog.Accepted);
                Assert.IsNull(dialog.ResultVariables);

                VariableRowViewModel countRow = FindRow(dialog.ViewModel, "count");
                dialog.ViewModel.SelectedVariable = countRow;
                dialog.Show();
                try
                {
                    FrameworkElement overlay = dialog.FindName("DeleteConfirmOverlay") as FrameworkElement;
                    Assert.IsNotNull(overlay, "XAML 应包含删除确认覆盖层");
                    Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);

                    dialog.ViewModel.RemoveVariableCommand.Execute(null);
                    Assert.IsTrue(dialog.ViewModel.IsDeleteConfirmVisible);
                    Assert.AreEqual(Visibility.Visible, overlay.Visibility, "删除被引用变量前必须显示引用清单确认面板");
                    TextBlock title = dialog.FindName("DeleteConfirmTitle") as TextBlock;
                    Assert.IsNotNull(title);
                    StringAssert.Contains(title.Text, "count");

                    dialog.ViewModel.CancelPendingDeleteCommand.Execute(null);
                    Assert.IsFalse(dialog.ViewModel.IsDeleteConfirmVisible);
                    Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);
                    Assert.IsTrue(dialog.ViewModel.Variables.Contains(countRow), "取消后必须保留变量");

                    dialog.ViewModel.RemoveVariableCommand.Execute(null);
                    Assert.AreEqual(Visibility.Visible, overlay.Visibility);
                    dialog.ViewModel.ConfirmPendingDeleteCommand.Execute(null);
                    Assert.AreEqual(Visibility.Collapsed, overlay.Visibility);
                    Assert.IsFalse(dialog.ViewModel.Variables.Contains(countRow));
                }
                finally
                {
                    if (dialog.IsVisible)
                    {
                        dialog.Close();
                    }
                }

                Assert.IsFalse(dialog.Accepted);
                Assert.IsNull(dialog.ResultVariables);
                JArray afterNodes = new JArray();
                CollectParameterSnapshots(nodes, afterNodes);
                Assert.IsTrue(JToken.DeepEquals(nodeSnapshot, afterNodes), "确认删除变量后节点参数必须保持原样");

                // 2) 校验失败不关闭，修正后确认返回变量表快照
                var confirmDialog = new VariableManagerDialog(new VariableManagerRequest("定位流程", table, nodes));
                VariableRowViewModel added = confirmDialog.ViewModel.AddVariable();
                added.DefaultValueText = "abc";
                confirmDialog.Show();
                try
                {
                    confirmDialog.Confirm();
                    Assert.IsTrue(confirmDialog.IsVisible, "校验失败时弹窗不得关闭");
                    Assert.IsFalse(confirmDialog.Accepted);
                    Assert.IsNull(confirmDialog.ResultVariables);
                    Assert.AreSame(added, confirmDialog.ViewModel.SelectedVariable);
                    Assert.IsFalse(string.IsNullOrEmpty(confirmDialog.ViewModel.ErrorMessage));

                    added.DefaultValueText = "12.5";
                    confirmDialog.Confirm();
                    Assert.IsFalse(confirmDialog.IsVisible);
                    Assert.IsTrue(confirmDialog.Accepted);
                    Assert.IsNotNull(confirmDialog.ResultVariables);
                    Assert.AreEqual(12.5, confirmDialog.ResultVariables.Numbers["var_5"]);
                    Assert.AreEqual(1.5, confirmDialog.ResultVariables.Numbers["count"]);
                    Assert.AreEqual("hello", confirmDialog.ResultVariables.Text["title"]);
                }
                finally
                {
                    if (confirmDialog.IsVisible)
                    {
                        confirmDialog.Close();
                    }
                }

                // 3) 取消零脏写
                var cancelDialog = new VariableManagerDialog(new VariableManagerRequest("定位流程", table, nodes));
                cancelDialog.ViewModel.SelectedVariable.DefaultValueText = "999";
                cancelDialog.ViewModel.SelectedVariable.Name = "renamed";
                cancelDialog.Show();
                try
                {
                    cancelDialog.Cancel();
                    Assert.IsFalse(cancelDialog.IsVisible);
                }
                finally
                {
                    if (cancelDialog.IsVisible)
                    {
                        cancelDialog.Close();
                    }
                }

                Assert.IsFalse(cancelDialog.Accepted);
                Assert.IsNull(cancelDialog.ResultVariables);
                Assert.AreEqual(3L, table.Integers["retry"]);
                Assert.IsFalse(table.Flags.ContainsKey("renamed"));

                // 4) 只读保护：确定按钮禁用、命令禁用、确认不关闭
                var readOnlyDialog = new VariableManagerDialog(new VariableManagerRequest("定位流程", table, nodes, true));
                readOnlyDialog.Show();
                try
                {
                    readOnlyDialog.ApplyTemplate();
                    Button confirmButton = readOnlyDialog.Template.FindName("ConfirmButton", readOnlyDialog) as Button;
                    Assert.IsNotNull(confirmButton);
                    Assert.IsFalse(confirmButton.IsEnabled, "只读保护下确定保存按钮必须禁用");
                    Assert.AreEqual("关闭", readOnlyDialog.CancelText);
                    Assert.IsFalse(readOnlyDialog.ViewModel.IsEditorEnabled);
                    Assert.IsFalse(readOnlyDialog.ViewModel.AddVariableCommand.CanExecute(null));
                    Assert.IsFalse(readOnlyDialog.ViewModel.RemoveVariableCommand.CanExecute(null));

                    readOnlyDialog.Confirm();
                    Assert.IsTrue(readOnlyDialog.IsVisible);
                    Assert.IsFalse(readOnlyDialog.Accepted);
                    Assert.IsNull(readOnlyDialog.ResultVariables);
                    StringAssert.Contains(readOnlyDialog.ViewModel.ErrorMessage, "只读");
                }
                finally
                {
                    if (readOnlyDialog.IsVisible)
                    {
                        readOnlyDialog.Close();
                    }
                }

                readOnlyDialog.Cancel();
                Assert.IsFalse(readOnlyDialog.Accepted);
                Assert.IsNull(readOnlyDialog.ResultVariables);
            });
        }

        // ===================== 测试夹具与断言辅助 =====================

        private static CommsChannelConfig TcpChannel(string id, string name, string protocol, string host, int port, int timeoutMs)
        {
            CommsChannelConfig channel = MakeChannel(id, name, protocol, timeoutMs);
            channel.Host = host;
            channel.Port = port;
            channel.Framing = "CrLf";
            return channel;
        }

        private static CommsChannelConfig MakeChannel(string id, string name, string protocol, int timeoutMs)
        {
            return new CommsChannelConfig
            {
                Id = id,
                Name = name,
                Protocol = protocol,
                Enabled = false,
                Host = string.Empty,
                Port = 0,
                SerialPort = string.Empty,
                BaudRate = 0,
                TimeoutMs = timeoutMs,
                Framing = "CrLf",
                Note = string.Empty
            };
        }

        private static CommsChannelConfig EmptyIdChannel()
        {
            return MakeChannel("", "名称", "PlcMock", 100);
        }

        private static IReadOnlyList<StudioCommsValidationIssue> ValidateSingle(CommsChannelConfig channel)
        {
            var document = new StudioCommsDocument();
            document.Channels.Add(channel);
            return StudioCommsConfigService.Validate(document);
        }

        private static string ExpectSingleIssue(CommsChannelConfig channel, string expectedMessagePart)
        {
            IReadOnlyList<StudioCommsValidationIssue> issues = ValidateSingle(channel);
            Assert.AreEqual(1, issues.Count, "期望恰好 1 条校验问题，实际：" + DescribeIssues(issues));
            StringAssert.Contains(issues[0].Message, expectedMessagePart);
            return issues[0].FieldName;
        }

        private static string DescribeIssues(IReadOnlyList<StudioCommsValidationIssue> issues)
        {
            var parts = new List<string>();
            foreach (StudioCommsValidationIssue issue in issues)
            {
                parts.Add(issue.FieldName + ":" + issue.Message);
            }

            return string.Join(" | ", parts);
        }

        private static string[] PropertyNames(JObject obj)
        {
            var names = new List<string>();
            foreach (JProperty property in obj.Properties())
            {
                names.Add(property.Name);
            }

            return names.ToArray();
        }

        private static JObject BuildSampleCommsExtension()
        {
            const string json = "{\n"
                + "  \"vendorMeta\": { \"owner\": \"qa\" },\n"
                + "  \"channels\": [\n"
                + "    {\n"
                + "      \"id\": \"plc_main\",\n"
                + "      \"vendorFlag\": true,\n"
                + "      \"name\": \"主控 PLC\",\n"
                + "      \"protocol\": \"TcpClient\",\n"
                + "      \"enabled\": false,\n"
                + "      \"host\": \"127.0.0.1\",\n"
                + "      \"port\": 502,\n"
                + "      \"serialPort\": \"COM1\",\n"
                + "      \"baudRate\": 115200,\n"
                + "      \"timeoutMs\": 3000,\n"
                + "      \"framing\": \"CrLf\",\n"
                + "      \"note\": \"\"\n"
                + "    },\n"
                + "    {\n"
                + "      \"id\": \"serial_1\",\n"
                + "      \"name\": \"扫码枪\",\n"
                + "      \"protocol\": \"Serial\",\n"
                + "      \"enabled\": false,\n"
                + "      \"host\": \"\",\n"
                + "      \"port\": 0,\n"
                + "      \"serialPort\": \"COM3\",\n"
                + "      \"baudRate\": 9600,\n"
                + "      \"timeoutMs\": 1000,\n"
                + "      \"framing\": \"CrLf\",\n"
                + "      \"note\": \"\"\n"
                + "    }\n"
                + "  ],\n"
                + "  \"version\": 1,\n"
                + "  \"tailKey\": \"keep-tail\"\n"
                + "}";
            return JObject.Parse(json);
        }

        private static VariableTable BuildSampleVariableTable()
        {
            var table = new VariableTable();
            table.Numbers["count"] = 1.5;
            table.Integers["retry"] = 3;
            table.Flags["done"] = false;
            table.Text["title"] = "hello";
            return table;
        }

        private static List<ProjectNode> BuildSampleVariableNodes()
        {
            return new List<ProjectNode>
            {
                new ProjectNode
                {
                    Id = "n1",
                    ToolTypeId = ToolTypeIds.Assign,
                    Name = "赋值0",
                    Parameters = new JObject { ["target"] = "count", ["value"] = "1" }
                },
                new ProjectNode
                {
                    Id = "n2",
                    ToolTypeId = ToolTypeIds.DataCompute,
                    Name = "计算0",
                    Parameters = new JObject { ["expression"] = "$count + 1", ["output"] = "title" }
                },
                new ConditionBlockNode
                {
                    Id = "n3",
                    Name = "条件0",
                    Parameters = new JObject { ["mFuncStr1"] = "$title" },
                    Then = new List<ProjectNode>(),
                    Else = new List<ProjectNode>()
                }
            };
        }

        private static VariableRowViewModel FindRow(VariableManagerViewModel viewModel, string name)
        {
            foreach (VariableRowViewModel row in viewModel.Variables)
            {
                if (string.Equals(row.Name, name, StringComparison.Ordinal))
                {
                    return row;
                }
            }

            Assert.Fail("未找到变量行：" + name);
            return null;
        }

        private static string[] VariableNames(IEnumerable<VariableRowViewModel> rows)
        {
            var names = new List<string>();
            foreach (VariableRowViewModel row in rows)
            {
                names.Add(row.Name);
            }

            return names.ToArray();
        }

        private static void CollectParameterSnapshots(IReadOnlyList<ProjectNode> nodes, JArray target)
        {
            if (nodes == null)
            {
                return;
            }

            foreach (ProjectNode node in nodes)
            {
                if (node == null)
                {
                    continue;
                }

                target.Add(node.Parameters == null ? new JObject() : node.Parameters.DeepClone());
                ConditionBlockNode condition = node as ConditionBlockNode;
                if (condition != null)
                {
                    CollectParameterSnapshots(condition.Then, target);
                    CollectParameterSnapshots(condition.Else, target);
                }

                LoopBlockNode loop = node as LoopBlockNode;
                if (loop != null)
                {
                    CollectParameterSnapshots(loop.Body, target);
                }
            }
        }

        private static void AssertUsage(
            IReadOnlyList<VariableReferenceUsage> usages,
            string nodeName,
            string fieldPath,
            string branchPath,
            VariableReferenceKind kind,
            string rawText)
        {
            foreach (VariableReferenceUsage usage in usages)
            {
                if (string.Equals(usage.NodeName, nodeName, StringComparison.Ordinal)
                    && string.Equals(usage.FieldPath, fieldPath, StringComparison.Ordinal)
                    && string.Equals(usage.BranchPath, branchPath, StringComparison.Ordinal)
                    && usage.Kind == kind
                    && string.Equals(usage.RawText, rawText, StringComparison.Ordinal))
                {
                    return;
                }
            }

            Assert.Fail("未找到期望引用：" + nodeName + " @ " + branchPath + " · " + fieldPath + " · " + rawText + " · " + kind);
        }

        private static bool ContainsText(DependencyObject root, string expected)
        {
            if (root == null)
            {
                return false;
            }

            TextBlock textBlock = root as TextBlock;
            if (textBlock != null && string.Equals(textBlock.Text, expected, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (object child in LogicalTreeHelper.GetChildren(root))
            {
                DependencyObject childObject = child as DependencyObject;
                if (childObject != null && ContainsText(childObject, expected))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
