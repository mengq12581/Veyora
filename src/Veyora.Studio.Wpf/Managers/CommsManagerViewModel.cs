using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Newtonsoft.Json.Linq;

namespace Veyora.Studio.Wpf.Managers
{
    /// <summary>
    /// 通信配置弹窗视图模型（离线配置模式）：对工程扩展段 <c>extensions["studio.comms"]</c> 做深拷贝草稿，
    /// 仅编辑工程配置，绝不连接真实设备或打开任何网络/串口端口；
    /// 校验与写出全部委托 <see cref="StudioCommsConfigService"/>，未知扩展字段原位保留；
    /// 只读保护时禁用新增/编辑/删除与保存，仅允许查看并关闭。
    /// </summary>
    public sealed class CommsManagerViewModel : ObservableObject
    {
        /// <summary>离线配置模式醒目文案（界面与测试共用同一常量）。</summary>
        public const string OfflineModeBanner = "离线配置模式 · 仅编辑工程配置，不连接真实设备或打开端口";

        /// <summary>只读保护提示文案。</summary>
        public const string ReadOnlyNotice = "当前工程处于只读保护状态：仅可查看通信配置，新增、编辑、删除与保存均已禁用。";

        /// <summary>可编辑提示文案。</summary>
        public const string EditableNotice = "通道配置保存于工程扩展段 studio.comms（version 1）；顶层与通道内的未知扩展字段将原位保留。";

        /// <summary>只读状态下尝试保存时的拒绝提示。</summary>
        public const string ReadOnlyRejectedMessage = "当前为只读保护视图，禁止保存通信配置。";

        private static readonly IReadOnlyList<string> FramingOptionList =
            new ReadOnlyCollection<string>(new[] { "CrLf", "Lf", "Cr", "None" });

        private readonly StudioCommsDocument _sourceDocument;
        private readonly ObservableCollection<CommsChannelRowViewModel> _channels = new ObservableCollection<CommsChannelRowViewModel>();
        private readonly RelayCommand _addChannelCommand;
        private readonly RelayCommand _removeChannelCommand;
        private CommsChannelRowViewModel _selectedChannel;
        private string _errorMessage = string.Empty;

        /// <summary>按请求读取通信配置草稿并初始化视图模型；不修改传入扩展对象。</summary>
        public CommsManagerViewModel(CommsManagerRequest request)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            IsReadOnly = request.IsReadOnly;
            _sourceDocument = StudioCommsConfigService.Read(request.CurrentExtension);
            foreach (CommsChannelConfig channel in _sourceDocument.Channels)
            {
                if (channel != null)
                {
                    _channels.Add(new CommsChannelRowViewModel(channel, false));
                }
            }

            NoticeText = IsReadOnly ? ReadOnlyNotice : EditableNotice;
            _addChannelCommand = new RelayCommand(ExecuteAddChannel, CanModify);
            _removeChannelCommand = new RelayCommand(ExecuteRemoveChannel, CanRemoveChannel);
            _channels.CollectionChanged += OnChannelsCollectionChanged;
            if (_channels.Count > 0)
            {
                SelectedChannel = _channels[0];
            }
        }

        /// <summary>离线配置模式醒目文案。</summary>
        public string OfflineBannerText
        {
            get { return OfflineModeBanner; }
        }

        /// <summary>是否只读保护（true 时禁止新增/编辑/删除与保存）。</summary>
        public bool IsReadOnly { get; }

        /// <summary>是否允许编辑（非只读）。</summary>
        public bool IsEditable
        {
            get { return !IsReadOnly; }
        }

        /// <summary>右侧属性表单是否可编辑（非只读且已选中一条通道）。</summary>
        public bool IsEditorEnabled
        {
            get { return IsEditable && SelectedChannel != null; }
        }

        /// <summary>顶部提示文案（只读保护或配置说明）。</summary>
        public string NoticeText { get; }

        /// <summary>草稿通道列表（独立于宿主原始扩展对象）。</summary>
        public ObservableCollection<CommsChannelRowViewModel> Channels
        {
            get { return _channels; }
        }

        /// <summary>协议下拉候选（固定 5 种合法协议）。</summary>
        public IReadOnlyList<string> ProtocolOptions
        {
            get { return StudioCommsConfigService.SupportedProtocols; }
        }

        /// <summary>帧格式下拉建议值（可自由输入）。</summary>
        public IReadOnlyList<string> FramingOptions
        {
            get { return FramingOptionList; }
        }

        /// <summary>新增通道命令（只读时不可执行）。</summary>
        public RelayCommand AddChannelCommand
        {
            get { return _addChannelCommand; }
        }

        /// <summary>删除选中通道命令（只读或未选中时不可执行）。</summary>
        public RelayCommand RemoveChannelCommand
        {
            get { return _removeChannelCommand; }
        }

        /// <summary>当前选中的通道行。</summary>
        public CommsChannelRowViewModel SelectedChannel
        {
            get { return _selectedChannel; }
            set
            {
                if (ReferenceEquals(_selectedChannel, value))
                {
                    return;
                }

                _selectedChannel = value;
                OnPropertyChanged("SelectedChannel");
                OnPropertyChanged("IsEditorEnabled");
            }
        }

        /// <summary>当前校验/保存错误提示（空串表示无错误）。</summary>
        public string ErrorMessage
        {
            get { return _errorMessage; }
            set
            {
                string next = value ?? string.Empty;
                if (SetProperty(ref _errorMessage, next))
                {
                    OnPropertyChanged("HasError");
                }
            }
        }

        /// <summary>是否存在错误提示。</summary>
        public bool HasError
        {
            get { return !string.IsNullOrEmpty(_errorMessage); }
        }

        /// <summary>左侧列表摘要文案。</summary>
        public string ListSummaryText
        {
            get { return "共 " + _channels.Count.ToString(CultureInfo.InvariantCulture) + " 条通道"; }
        }

        /// <summary>新增一条默认通道并选中；只读时返回 null 并显示拒绝提示。</summary>
        public CommsChannelRowViewModel AddChannel()
        {
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return null;
            }

            CommsChannelConfig template = CommsChannelConfig.CreateDefault();
            int ordinal = _channels.Count + 1;
            template.Id = GenerateUniqueChannelId();
            template.Name = "新通道 " + ordinal.ToString(CultureInfo.InvariantCulture);
            var row = new CommsChannelRowViewModel(template, true);
            _channels.Add(row);
            SelectedChannel = row;
            ErrorMessage = string.Empty;
            return row;
        }

        /// <summary>
        /// 全量校验并写出扩展对象（<c>version = 1</c>）；校验失败时定位首个出错通道行并返回 false（输出 null）。
        /// </summary>
        public bool TryBuildResult(out JObject extension)
        {
            extension = null;
            if (IsReadOnly)
            {
                ErrorMessage = ReadOnlyRejectedMessage;
                return false;
            }

            StudioCommsDocument document = BuildDocument();
            IReadOnlyList<StudioCommsValidationIssue> issues = StudioCommsConfigService.Validate(document);
            foreach (CommsChannelRowViewModel row in _channels)
            {
                row.ClearError();
            }

            if (issues.Count > 0)
            {
                foreach (StudioCommsValidationIssue issue in issues)
                {
                    if (issue.ChannelIndex >= 0 && issue.ChannelIndex < _channels.Count)
                    {
                        _channels[issue.ChannelIndex].SetError(issue.Message);
                    }
                }

                StudioCommsValidationIssue first = issues[0];
                CommsChannelRowViewModel target = first.ChannelIndex >= 0 && first.ChannelIndex < _channels.Count
                    ? _channels[first.ChannelIndex]
                    : SelectedChannel;
                if (target != null)
                {
                    SelectedChannel = target;
                }

                string label = target == null
                    ? "通信配置"
                    : "第 " + (first.ChannelIndex + 1).ToString(CultureInfo.InvariantCulture) + " 条通道「" + target.DisplayName + "」";
                ErrorMessage = "无法保存通信配置：" + label + "：" + first.Message;
                return false;
            }

            ErrorMessage = string.Empty;
            extension = StudioCommsConfigService.Write(document);
            return true;
        }

        private StudioCommsDocument BuildDocument()
        {
            var document = new StudioCommsDocument();
            document.SourceExtension = _sourceDocument.SourceExtension;
            foreach (CommsChannelRowViewModel row in _channels)
            {
                document.Channels.Add(row.ToConfig());
            }

            foreach (JToken token in _sourceDocument.PreservedNonObjectEntries)
            {
                document.PreservedNonObjectEntries.Add(token);
            }

            return document;
        }

        private bool CanModify()
        {
            return IsEditable;
        }

        private bool CanRemoveChannel()
        {
            return IsEditable && SelectedChannel != null;
        }

        private void ExecuteAddChannel()
        {
            AddChannel();
        }

        private void ExecuteRemoveChannel()
        {
            CommsChannelRowViewModel row = SelectedChannel;
            if (row == null || IsReadOnly)
            {
                return;
            }

            int index = _channels.IndexOf(row);
            if (index < 0)
            {
                return;
            }

            _channels.RemoveAt(index);
            SelectedChannel = _channels.Count == 0 ? null : _channels[Math.Min(index, _channels.Count - 1)];
            ErrorMessage = string.Empty;
        }

        private void OnChannelsCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged("ListSummaryText");
        }

        private string GenerateUniqueChannelId()
        {
            int suffix = _channels.Count + 1;
            while (true)
            {
                string candidate = "channel_" + suffix.ToString(CultureInfo.InvariantCulture);
                bool exists = false;
                foreach (CommsChannelRowViewModel row in _channels)
                {
                    if (string.Equals((row.Id ?? string.Empty).Trim(), candidate, StringComparison.Ordinal))
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    return candidate;
                }

                suffix++;
            }
        }
    }

    /// <summary>
    /// 通信配置单通道草稿：保留原始通道 JSON 深拷贝（未知字段原位保留），编辑仅发生在内存草稿；
    /// 网络/串口字段组按当前协议联动启用，但校验以 <see cref="StudioCommsConfigService.Validate"/> 为唯一口径。
    /// </summary>
    public sealed class CommsChannelRowViewModel : ObservableObject
    {
        private readonly JObject _sourceObject;
        private string _id;
        private string _name;
        private string _protocol;
        private bool _enabled;
        private string _host;
        private string _portText;
        private string _serialPort;
        private string _baudRateText;
        private string _timeoutMsText;
        private string _framing;
        private string _note;
        private bool _hasError;
        private string _errorText = string.Empty;

        internal CommsChannelRowViewModel(CommsChannelConfig config, bool isNew)
        {
            CommsChannelConfig template = config ?? CommsChannelConfig.CreateDefault();
            _sourceObject = isNew || template.SourceObject == null ? null : (JObject)template.SourceObject.DeepClone();
            _id = template.Id ?? string.Empty;
            _name = template.Name ?? string.Empty;
            _protocol = template.Protocol ?? string.Empty;
            _enabled = template.Enabled;
            _host = template.Host ?? string.Empty;
            _portText = template.Port.ToString(CultureInfo.InvariantCulture);
            _serialPort = template.SerialPort ?? string.Empty;
            _baudRateText = template.BaudRate.ToString(CultureInfo.InvariantCulture);
            _timeoutMsText = template.TimeoutMs.ToString(CultureInfo.InvariantCulture);
            _framing = template.Framing ?? string.Empty;
            _note = template.Note ?? string.Empty;
        }

        /// <summary>通道唯一 ID。</summary>
        public string Id
        {
            get { return _id; }
            set
            {
                if (SetProperty(ref _id, value ?? string.Empty))
                {
                    OnPropertyChanged("DisplayName");
                }
            }
        }

        /// <summary>通道名称。</summary>
        public string Name
        {
            get { return _name; }
            set
            {
                if (SetProperty(ref _name, value ?? string.Empty))
                {
                    OnPropertyChanged("DisplayName");
                }
            }
        }

        /// <summary>协议（TcpClient / TcpServer / Serial / ModbusTcp / PlcMock）。</summary>
        public string Protocol
        {
            get { return _protocol; }
            set
            {
                if (SetProperty(ref _protocol, value ?? string.Empty))
                {
                    OnPropertyChanged("IsNetworkProtocol");
                    OnPropertyChanged("IsSerialProtocol");
                    OnPropertyChanged("ProtocolHint");
                    OnPropertyChanged("ProtocolText");
                }
            }
        }

        /// <summary>是否启用该通道配置（仅落盘，不触发真实连接）。</summary>
        public bool Enabled
        {
            get { return _enabled; }
            set { SetProperty(ref _enabled, value); }
        }

        /// <summary>主机地址（网络协议必填）。</summary>
        public string Host
        {
            get { return _host; }
            set { SetProperty(ref _host, value ?? string.Empty); }
        }

        /// <summary>端口文本（网络协议须为 1..65535 整数）。</summary>
        public string PortText
        {
            get { return _portText; }
            set { SetProperty(ref _portText, value ?? string.Empty); }
        }

        /// <summary>串口名称（串口协议必填）。</summary>
        public string SerialPort
        {
            get { return _serialPort; }
            set { SetProperty(ref _serialPort, value ?? string.Empty); }
        }

        /// <summary>波特率文本（串口协议须大于 0）。</summary>
        public string BaudRateText
        {
            get { return _baudRateText; }
            set { SetProperty(ref _baudRateText, value ?? string.Empty); }
        }

        /// <summary>超时时间文本（毫秒，须大于 0）。</summary>
        public string TimeoutMsText
        {
            get { return _timeoutMsText; }
            set { SetProperty(ref _timeoutMsText, value ?? string.Empty); }
        }

        /// <summary>帧格式约定。</summary>
        public string Framing
        {
            get { return _framing; }
            set { SetProperty(ref _framing, value ?? string.Empty); }
        }

        /// <summary>备注。</summary>
        public string Note
        {
            get { return _note; }
            set { SetProperty(ref _note, value ?? string.Empty); }
        }

        /// <summary>是否为网络协议（联动启用主机与端口字段）。</summary>
        public bool IsNetworkProtocol
        {
            get { return StudioCommsConfigService.IsNetworkProtocol(Protocol); }
        }

        /// <summary>是否为串口协议（联动启用串口与波特率字段）。</summary>
        public bool IsSerialProtocol
        {
            get { return StudioCommsConfigService.IsSerialProtocol(Protocol); }
        }

        /// <summary>当前协议对应的字段填写提示。</summary>
        public string ProtocolHint
        {
            get
            {
                if (IsNetworkProtocol)
                {
                    return "网络协议：需填写主机地址 host 与 1..65535 端口 port；本界面仅保存配置，不会发起连接。";
                }

                if (IsSerialProtocol)
                {
                    return "串口协议：需填写串口名称 serialPort 与大于 0 的波特率 baudRate；本界面仅保存配置，不会打开串口。";
                }

                if (string.Equals(Protocol, StudioCommsConfigService.ProtocolPlcMock, StringComparison.Ordinal))
                {
                    return "模拟协议（PlcMock）：不连接真实设备，仅需填写大于 0 的超时时间 timeoutMs。";
                }

                return "协议不在支持列表中，请从下拉列表选择 TcpClient / TcpServer / Serial / ModbusTcp / PlcMock。";
            }
        }

        /// <summary>该行是否存在校验错误。</summary>
        public bool HasError
        {
            get { return _hasError; }
            private set { SetProperty(ref _hasError, value); }
        }

        /// <summary>该行校验错误说明。</summary>
        public string ErrorText
        {
            get { return _errorText; }
            private set { SetProperty(ref _errorText, value ?? string.Empty); }
        }

        /// <summary>列表显示名（名称优先，其次 ID，均空时占位）。</summary>
        public string DisplayName
        {
            get
            {
                string name = (_name ?? string.Empty).Trim();
                if (name.Length > 0)
                {
                    return name;
                }

                string id = (_id ?? string.Empty).Trim();
                return id.Length > 0 ? id : "(未命名通道)";
            }
        }

        /// <summary>列表副标题（协议名或未选协议）。</summary>
        public string ProtocolText
        {
            get
            {
                string protocol = (_protocol ?? string.Empty).Trim();
                return protocol.Length == 0 ? "未选择协议" : protocol;
            }
        }

        internal void SetError(string message)
        {
            ErrorText = message ?? string.Empty;
            HasError = ErrorText.Length > 0;
        }

        internal void ClearError()
        {
            SetError(string.Empty);
        }

        internal CommsChannelConfig ToConfig()
        {
            var config = new CommsChannelConfig
            {
                Id = (_id ?? string.Empty).Trim(),
                Name = (_name ?? string.Empty).Trim(),
                Protocol = (_protocol ?? string.Empty).Trim(),
                Enabled = _enabled,
                Host = (_host ?? string.Empty).Trim(),
                Port = ParseIntOrFallback(_portText, -1),
                SerialPort = (_serialPort ?? string.Empty).Trim(),
                BaudRate = ParseIntOrFallback(_baudRateText, -1),
                TimeoutMs = ParseIntOrFallback(_timeoutMsText, -1),
                Framing = (_framing ?? string.Empty).Trim(),
                Note = _note ?? string.Empty
            };
            config.AttachSourceObject(_sourceObject);
            return config;
        }

        private static int ParseIntOrFallback(string text, int fallback)
        {
            int parsed;
            return int.TryParse((text ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : fallback;
        }
    }
}
