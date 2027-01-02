using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using Newtonsoft.Json.Linq;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 单条离线通信通道配置（<c>extensions["studio.comms"].channels[i]</c> 的强类型模型）。
    /// 仅描述工程配置，不持有、不创建任何网络套接字或串口句柄；
    /// <see cref="SourceObject"/> 保留原始通道对象（深拷贝），写出时据此原位保留未知扩展字段。
    /// </summary>
    public sealed class CommsChannelConfig
    {
        /// <summary>通道唯一 ID（非空、Ordinal 唯一）。</summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>通道显示名称（非空）。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>协议名：TcpClient / TcpServer / Serial / ModbusTcp / PlcMock。</summary>
        public string Protocol { get; set; } = StudioCommsConfigService.ProtocolTcpClient;

        /// <summary>工程内是否启用该通道配置（仅落盘标记，绝不触发真实连接）。</summary>
        public bool Enabled { get; set; }

        /// <summary>主机地址（网络协议必填）。</summary>
        public string Host { get; set; } = string.Empty;

        /// <summary>端口（网络协议须为 1..65535）。</summary>
        public int Port { get; set; }

        /// <summary>串口名称（串口协议必填，如 COM1）。</summary>
        public string SerialPort { get; set; } = string.Empty;

        /// <summary>波特率（串口协议须大于 0）。</summary>
        public int BaudRate { get; set; }

        /// <summary>通信超时（毫秒，须大于 0）。</summary>
        public int TimeoutMs { get; set; }

        /// <summary>帧格式约定（如 CrLf / Lf / None）。</summary>
        public string Framing { get; set; } = string.Empty;

        /// <summary>备注。</summary>
        public string Note { get; set; } = string.Empty;

        /// <summary>读取时的原始通道 JSON 对象深拷贝（含未知扩展字段）；新建通道为 null。</summary>
        public JObject SourceObject { get; private set; }

        /// <summary>是否为网络协议（TcpClient / TcpServer / ModbusTcp）。</summary>
        public bool IsNetworkProtocol
        {
            get { return StudioCommsConfigService.IsNetworkProtocol(Protocol); }
        }

        /// <summary>是否为串口协议（Serial）。</summary>
        public bool IsSerialProtocol
        {
            get { return StudioCommsConfigService.IsSerialProtocol(Protocol); }
        }

        /// <summary>创建默认的新通道配置（仅内存草稿，离线配置，不连接任何设备）。</summary>
        public static CommsChannelConfig CreateDefault()
        {
            return new CommsChannelConfig
            {
                Id = string.Empty,
                Name = string.Empty,
                Protocol = StudioCommsConfigService.ProtocolTcpClient,
                Enabled = false,
                Host = "127.0.0.1",
                Port = 502,
                SerialPort = "COM1",
                BaudRate = 115200,
                TimeoutMs = 3000,
                Framing = "CrLf",
                Note = string.Empty
            };
        }

        /// <summary>深拷贝当前通道配置（保留 SourceObject 原件以便原位写出未知字段）。</summary>
        public CommsChannelConfig Clone()
        {
            var clone = new CommsChannelConfig
            {
                Id = Id,
                Name = Name,
                Protocol = Protocol,
                Enabled = Enabled,
                Host = Host,
                Port = Port,
                SerialPort = SerialPort,
                BaudRate = BaudRate,
                TimeoutMs = TimeoutMs,
                Framing = Framing,
                Note = Note,
                SourceObject = SourceObject == null ? null : (JObject)SourceObject.DeepClone()
            };
            return clone;
        }

        internal void AttachSourceObject(JObject source)
        {
            SourceObject = source == null ? null : (JObject)source.DeepClone();
        }
    }

    /// <summary>
    /// 通信配置离线文档模型：通道草稿列表 + 读取时顶层扩展对象深拷贝（保留顶层未知字段）+ 非对象原始条目。
    /// </summary>
    public sealed class StudioCommsDocument
    {
        /// <summary>通道草稿列表（顺序即写出顺序）。</summary>
        public List<CommsChannelConfig> Channels { get; } = new List<CommsChannelConfig>();

        /// <summary>读取时的原始扩展对象深拷贝；新建配置为 null。</summary>
        public JObject SourceExtension { get; internal set; }

        /// <summary>原始 channels 数组中非对象的畸形条目（原样保留，写出时置于末尾）。</summary>
        public List<JToken> PreservedNonObjectEntries { get; } = new List<JToken>();
    }

    /// <summary>通信配置单条校验问题（定位到通道索引、通道 ID 与字段名）。</summary>
    public sealed class StudioCommsValidationIssue
    {
        /// <summary>创建校验问题。</summary>
        public StudioCommsValidationIssue(int channelIndex, string channelId, string fieldName, string message)
        {
            ChannelIndex = channelIndex;
            ChannelId = channelId ?? string.Empty;
            FieldName = fieldName ?? string.Empty;
            Message = message ?? string.Empty;
        }

        /// <summary>通道索引（从 0 开始；顶层问题为 -1）。</summary>
        public int ChannelIndex { get; }

        /// <summary>所属通道 ID（可能为空）。</summary>
        public string ChannelId { get; }

        /// <summary>出错字段名（如 id / name / protocol / host / port / serialPort / baudRate / timeoutMs）。</summary>
        public string FieldName { get; }

        /// <summary>中文错误说明。</summary>
        public string Message { get; }

        /// <inheritdoc />
        public override string ToString()
        {
            return Message;
        }
    }

    /// <summary>
    /// 通信配置离线通道列表读写与校验服务（纯静态无状态，零设备/端口副作用）：
    /// 持久化位置为工程 <c>Extensions["studio.comms"]</c>，<c>version = 1</c>；
    /// 顶层与通道内未知扩展字段一律原位保留，绝不修改 schemaVersion 或破坏 v1/v2 兼容。
    /// </summary>
    public static class StudioCommsConfigService
    {
        /// <summary>工程扩展段键名。</summary>
        public const string ExtensionKey = "studio.comms";

        /// <summary>当前通信配置扩展结构版本号。</summary>
        public const int CurrentVersion = 1;

        /// <summary>TCP 客户端协议标识。</summary>
        public const string ProtocolTcpClient = "TcpClient";

        /// <summary>TCP 服务端协议标识。</summary>
        public const string ProtocolTcpServer = "TcpServer";

        /// <summary>串口协议标识。</summary>
        public const string ProtocolSerial = "Serial";

        /// <summary>Modbus TCP 协议标识。</summary>
        public const string ProtocolModbusTcp = "ModbusTcp";

        /// <summary>PLC 模拟（离线占位）协议标识。</summary>
        public const string ProtocolPlcMock = "PlcMock";

        private static readonly IReadOnlyList<string> ProtocolList = new ReadOnlyCollection<string>(
            new[] { ProtocolTcpClient, ProtocolTcpServer, ProtocolSerial, ProtocolModbusTcp, ProtocolPlcMock });

        private static readonly string[] ChannelKnownKeyOrder =
        {
            "id", "name", "protocol", "enabled", "host", "port", "serialPort", "baudRate", "timeoutMs", "framing", "note"
        };

        private static readonly HashSet<string> ChannelKnownKeys =
            new HashSet<string>(ChannelKnownKeyOrder, StringComparer.Ordinal);

        /// <summary>支持的协议列表（固定顺序：TcpClient / TcpServer / Serial / ModbusTcp / PlcMock）。</summary>
        public static IReadOnlyList<string> SupportedProtocols
        {
            get { return ProtocolList; }
        }

        /// <summary>判断协议名是否为受支持的 5 种协议之一（Ordinal 精确匹配）。</summary>
        public static bool IsSupportedProtocol(string protocol)
        {
            if (string.IsNullOrEmpty(protocol))
            {
                return false;
            }

            for (int i = 0; i < ProtocolList.Count; i++)
            {
                if (string.Equals(ProtocolList[i], protocol, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>判断协议是否属于需要主机与端口的网络协议（TcpClient / TcpServer / ModbusTcp）。</summary>
        public static bool IsNetworkProtocol(string protocol)
        {
            return string.Equals(protocol, ProtocolTcpClient, StringComparison.Ordinal)
                || string.Equals(protocol, ProtocolTcpServer, StringComparison.Ordinal)
                || string.Equals(protocol, ProtocolModbusTcp, StringComparison.Ordinal);
        }

        /// <summary>判断协议是否为串口协议（Serial）。</summary>
        public static bool IsSerialProtocol(string protocol)
        {
            return string.Equals(protocol, ProtocolSerial, StringComparison.Ordinal);
        }

        /// <summary>创建空扩展对象（<c>{"version":1,"channels":[]}</c>）。</summary>
        public static JObject CreateEmptyExtension()
        {
            return new JObject
            {
                ["version"] = new JValue(CurrentVersion),
                ["channels"] = new JArray()
            };
        }

        /// <summary>
        /// 从工程扩展段读取通信配置草稿；<paramref name="extension"/> 为 null 或结构缺失时返回空文档。
        /// 未知键值与非对象原始条目被完整保留，读取绝不修改传入对象。
        /// </summary>
        public static StudioCommsDocument Read(JObject extension)
        {
            var document = new StudioCommsDocument();
            if (extension == null)
            {
                return document;
            }

            document.SourceExtension = (JObject)extension.DeepClone();
            JToken channelsToken;
            if (!extension.TryGetValue("channels", out channelsToken))
            {
                return document;
            }

            JArray array = channelsToken as JArray;
            if (array == null)
            {
                return document;
            }

            foreach (JToken item in array)
            {
                JObject channelObject = item as JObject;
                if (channelObject == null)
                {
                    if (item != null)
                    {
                        document.PreservedNonObjectEntries.Add(item.DeepClone());
                    }

                    continue;
                }

                var channel = new CommsChannelConfig
                {
                    Id = ReadString(channelObject, "id", string.Empty),
                    Name = ReadString(channelObject, "name", string.Empty),
                    Protocol = ReadString(channelObject, "protocol", string.Empty),
                    Enabled = ReadBool(channelObject, "enabled", false),
                    Host = ReadString(channelObject, "host", string.Empty),
                    Port = ReadInt(channelObject, "port", 0),
                    SerialPort = ReadString(channelObject, "serialPort", string.Empty),
                    BaudRate = ReadInt(channelObject, "baudRate", 0),
                    TimeoutMs = ReadInt(channelObject, "timeoutMs", 0),
                    Framing = ReadString(channelObject, "framing", string.Empty),
                    Note = ReadString(channelObject, "note", string.Empty)
                };
                channel.AttachSourceObject(channelObject);
                document.Channels.Add(channel);
            }

            return document;
        }

        /// <summary>
        /// 全量校验通道列表：id 非空且 Ordinal 唯一、name 非空、protocol 合法、
        /// 网络协议 host 非空且 1..65535 端口、串口协议 serialPort 非空且 baudRate &gt; 0、timeoutMs &gt; 0。
        /// </summary>
        public static IReadOnlyList<StudioCommsValidationIssue> Validate(StudioCommsDocument document)
        {
            var issues = new List<StudioCommsValidationIssue>();
            if (document == null)
            {
                return new ReadOnlyCollection<StudioCommsValidationIssue>(issues);
            }

            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < document.Channels.Count; i++)
            {
                CommsChannelConfig channel = document.Channels[i];
                if (channel == null)
                {
                    issues.Add(new StudioCommsValidationIssue(i, string.Empty, string.Empty, "通道配置不能为空项。"));
                    continue;
                }

                string id = (channel.Id ?? string.Empty).Trim();
                if (id.Length == 0)
                {
                    issues.Add(new StudioCommsValidationIssue(i, id, "id", "通道 ID 不能为空。"));
                }
                else if (!seenIds.Add(id))
                {
                    issues.Add(new StudioCommsValidationIssue(i, id, "id", "通道 ID 重复：" + id + "（通道 ID 必须唯一，区分大小写）。"));
                }

                if (string.IsNullOrWhiteSpace(channel.Name))
                {
                    issues.Add(new StudioCommsValidationIssue(i, id, "name", "通道名称不能为空。"));
                }

                string protocol = (channel.Protocol ?? string.Empty).Trim();
                if (!IsSupportedProtocol(protocol))
                {
                    issues.Add(new StudioCommsValidationIssue(
                        i,
                        id,
                        "protocol",
                        "协议不合法：" + (protocol.Length == 0 ? "(空)" : protocol)
                            + "（可选值：TcpClient / TcpServer / Serial / ModbusTcp / PlcMock）。"));
                }
                else if (IsNetworkProtocol(protocol))
                {
                    if (string.IsNullOrWhiteSpace(channel.Host))
                    {
                        issues.Add(new StudioCommsValidationIssue(i, id, "host", "网络协议必须填写主机地址 host。"));
                    }

                    if (channel.Port < 1 || channel.Port > 65535)
                    {
                        issues.Add(new StudioCommsValidationIssue(i, id, "port", "网络协议的端口 port 必须在 1..65535 范围内。"));
                    }
                }
                else if (IsSerialProtocol(protocol))
                {
                    if (string.IsNullOrWhiteSpace(channel.SerialPort))
                    {
                        issues.Add(new StudioCommsValidationIssue(i, id, "serialPort", "串口协议必须填写串口名称 serialPort。"));
                    }

                    if (channel.BaudRate <= 0)
                    {
                        issues.Add(new StudioCommsValidationIssue(i, id, "baudRate", "串口协议的波特率 baudRate 必须大于 0。"));
                    }
                }

                if (channel.TimeoutMs <= 0)
                {
                    issues.Add(new StudioCommsValidationIssue(i, id, "timeoutMs", "超时时间 timeoutMs 必须大于 0。"));
                }
            }

            return new ReadOnlyCollection<StudioCommsValidationIssue>(issues);
        }

        /// <summary>读取扩展对象并执行全量校验（便捷组合入口）。</summary>
        public static IReadOnlyList<StudioCommsValidationIssue> ValidateExtension(JObject extension)
        {
            return Validate(Read(extension));
        }

        /// <summary>校验不通过时抛出 <see cref="InvalidOperationException"/>（携带全部中文问题清单）。</summary>
        public static void ValidateOrThrow(StudioCommsDocument document)
        {
            IReadOnlyList<StudioCommsValidationIssue> issues = Validate(document);
            if (issues.Count == 0)
            {
                return;
            }

            var builder = new System.Text.StringBuilder();
            builder.Append("通信配置校验失败：");
            for (int i = 0; i < issues.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append("；");
                }

                builder.Append(issues[i].Message);
            }

            throw new InvalidOperationException(builder.ToString());
        }

        /// <summary>
        /// 将通道草稿写出为扩展对象（先全量校验，失败抛出 <see cref="InvalidOperationException"/>）：
        /// <c>version</c> 固定写出 1；顶层与通道内未知扩展字段按原顺序原位保留；
        /// 返回全新 <see cref="JObject"/>，不修改文档及其源对象。
        /// </summary>
        public static JObject Write(StudioCommsDocument document)
        {
            ValidateOrThrow(document);
            var result = new JObject();
            bool versionWritten = false;
            bool channelsWritten = false;
            if (document.SourceExtension != null)
            {
                foreach (JProperty property in document.SourceExtension.Properties())
                {
                    if (string.Equals(property.Name, "version", StringComparison.Ordinal))
                    {
                        result[property.Name] = new JValue(CurrentVersion);
                        versionWritten = true;
                    }
                    else if (string.Equals(property.Name, "channels", StringComparison.Ordinal))
                    {
                        result[property.Name] = BuildChannelsArray(document);
                        channelsWritten = true;
                    }
                    else
                    {
                        result[property.Name] = CloneToken(property.Value);
                    }
                }
            }

            if (!versionWritten)
            {
                result["version"] = new JValue(CurrentVersion);
            }

            if (!channelsWritten)
            {
                result["channels"] = BuildChannelsArray(document);
            }

            return result;
        }

        private static JArray BuildChannelsArray(StudioCommsDocument document)
        {
            var array = new JArray();
            foreach (CommsChannelConfig channel in document.Channels)
            {
                if (channel != null)
                {
                    array.Add(BuildChannelObject(channel));
                }
            }

            foreach (JToken preserved in document.PreservedNonObjectEntries)
            {
                array.Add(CloneToken(preserved));
            }

            return array;
        }

        private static JObject BuildChannelObject(CommsChannelConfig channel)
        {
            var result = new JObject();
            var written = new HashSet<string>(StringComparer.Ordinal);
            if (channel.SourceObject != null)
            {
                foreach (JProperty property in channel.SourceObject.Properties())
                {
                    if (ChannelKnownKeys.Contains(property.Name))
                    {
                        result[property.Name] = CreateKnownChannelValue(channel, property.Name);
                    }
                    else
                    {
                        result[property.Name] = CloneToken(property.Value);
                    }

                    written.Add(property.Name);
                }
            }

            foreach (string key in ChannelKnownKeyOrder)
            {
                if (!written.Contains(key))
                {
                    result[key] = CreateKnownChannelValue(channel, key);
                }
            }

            return result;
        }

        private static JToken CreateKnownChannelValue(CommsChannelConfig channel, string key)
        {
            switch (key)
            {
                case "id":
                    return new JValue(channel.Id ?? string.Empty);
                case "name":
                    return new JValue(channel.Name ?? string.Empty);
                case "protocol":
                    return new JValue(channel.Protocol ?? string.Empty);
                case "enabled":
                    return new JValue(channel.Enabled);
                case "host":
                    return new JValue(channel.Host ?? string.Empty);
                case "port":
                    return new JValue(channel.Port);
                case "serialPort":
                    return new JValue(channel.SerialPort ?? string.Empty);
                case "baudRate":
                    return new JValue(channel.BaudRate);
                case "timeoutMs":
                    return new JValue(channel.TimeoutMs);
                case "framing":
                    return new JValue(channel.Framing ?? string.Empty);
                case "note":
                    return new JValue(channel.Note ?? string.Empty);
                default:
                    return JValue.CreateNull();
            }
        }

        private static JToken CloneToken(JToken token)
        {
            return token == null ? JValue.CreateNull() : token.DeepClone();
        }

        private static string ReadString(JObject container, string name, string fallback)
        {
            JToken token;
            if (!container.TryGetValue(name, out token))
            {
                return fallback;
            }

            JValue value = token as JValue;
            if (value == null)
            {
                return fallback;
            }

            if (value.Type == JTokenType.String)
            {
                return (string)value.Value ?? string.Empty;
            }

            if (value.Type == JTokenType.Integer || value.Type == JTokenType.Float || value.Type == JTokenType.Boolean)
            {
                return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? string.Empty;
            }

            return fallback;
        }

        private static int ReadInt(JObject container, string name, int fallback)
        {
            JToken token;
            if (!container.TryGetValue(name, out token))
            {
                return fallback;
            }

            if (token.Type == JTokenType.Integer)
            {
                long parsed;
                if (long.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                    && parsed >= int.MinValue && parsed <= int.MaxValue)
                {
                    return (int)parsed;
                }

                return fallback;
            }

            if (token.Type == JTokenType.Float)
            {
                double number;
                if (double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number)
                    && !double.IsNaN(number) && !double.IsInfinity(number)
                    && Math.Floor(number) == number
                    && number >= int.MinValue && number <= int.MaxValue)
                {
                    return (int)number;
                }

                return fallback;
            }

            if (token.Type == JTokenType.String)
            {
                int parsed;
                if (int.TryParse(((string)token) ?? string.Empty, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                {
                    return parsed;
                }
            }

            return fallback;
        }

        private static bool ReadBool(JObject container, string name, bool fallback)
        {
            JToken token;
            if (!container.TryGetValue(name, out token))
            {
                return fallback;
            }

            if (token.Type == JTokenType.Boolean)
            {
                return (bool)((JValue)token).Value;
            }

            if (token.Type == JTokenType.String)
            {
                string text = ((string)((JValue)token).Value ?? string.Empty).Trim();
                if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return fallback;
        }
    }
}
