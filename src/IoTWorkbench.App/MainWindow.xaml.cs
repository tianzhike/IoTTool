using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;
using IoTWorkbench.Models;
using IoTWorkbench.Services;

namespace IoTWorkbench.App;

public partial class MainWindow : Window
{
    public static Array TagDataTypes => Enum.GetValues<TagDataType>();
    public ObservableCollection<DeviceProfile> Devices { get; } = new();
    public ObservableCollection<TagPoint> VisibleTags { get; } = new();
    public ObservableCollection<string> Logs { get; } = new();
    public ObservableCollection<NetworkDeviceRow> NetworkDevices { get; } = new();

    private readonly ConfigStore _configStore = new();
    private readonly Dictionary<string, IProtocolSession> _sessions = new();
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DeviceProfile? _editingDevice;
    private int _frameCount;
    private int _alertCount;
    private bool _isPolling;
    private IProtocolSession? _plcPageSession;
    private DeviceProfile? _plcPageProfile;
    private IMqttClient? _mqttClient;
    private bool _mqttConnected;
    private bool _darkTheme;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        ProtocolBox.ItemsSource = Enum.GetValues<DeviceProtocol>();
        NetworkGrid.ItemsSource = NetworkDevices;
        LoadNetworkInterfaces();
        Devices.CollectionChanged += (_, _) => UpdateCounters();
        _pollTimer.Tick += PollTimer_Tick;
        foreach (var device in _configStore.Load()) Devices.Add(device);
        if (Devices.Count > 0) DeviceList.SelectedIndex = 0;
        AddLog("工作区已加载，模拟设备可直接连接演示。", "INFO");
        UpdateCounters();
        WorkspaceTabs.SelectedIndex = 0;
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        _editingDevice = device;
        SelectedDeviceTitle.Text = device.Name;
        SelectedDeviceSubtitle.Text = $"{device.ProtocolLabel} · {device.Host}:{device.Port}";
        PopulateEditor(device);
        VisibleTags.Clear();
        foreach (var tag in device.Tags) VisibleTags.Add(tag);
        UpdateCounters();
    }

    private void PopulateEditor(DeviceProfile device)
    {
        DeviceNameBox.Text = device.Name;
        ProtocolBox.SelectedItem = device.Protocol;
        HostBox.Text = device.Host;
        PortBox.Text = device.Port.ToString(CultureInfo.InvariantCulture);
        SerialPortBox.Text = device.SerialPort;
        BaudRateBox.Text = device.BaudRate.ToString(CultureInfo.InvariantCulture);
        StationBox.Text = device.Station.ToString(CultureInfo.InvariantCulture);
        TimeoutBox.Text = device.Timeout.ToString(CultureInfo.InvariantCulture);
        RackBox.Text = device.Rack.ToString(CultureInfo.InvariantCulture);
        SlotBox.Text = device.Slot.ToString(CultureInfo.InvariantCulture);
    }

    private DeviceProfile ReadEditor(DeviceProfile? target = null)
    {
        target ??= new DeviceProfile();
        target.Name = string.IsNullOrWhiteSpace(DeviceNameBox.Text) ? "未命名设备" : DeviceNameBox.Text.Trim();
        target.Protocol = ProtocolBox.SelectedItem is DeviceProtocol protocol ? protocol : DeviceProtocol.ModbusTcp;
        target.Host = HostBox.Text.Trim();
        target.Port = ReadInt(PortBox.Text, 502);
        target.SerialPort = string.IsNullOrWhiteSpace(SerialPortBox.Text) ? "COM1" : SerialPortBox.Text.Trim();
        target.BaudRate = ReadInt(BaudRateBox.Text, 9600);
        target.Station = (byte)Math.Clamp(ReadInt(StationBox.Text, 1), 1, 247);
        target.Timeout = ReadInt(TimeoutBox.Text, 1500);
        target.Rack = (byte)Math.Clamp(ReadInt(RackBox.Text, 0), 0, 7);
        target.Slot = (byte)Math.Clamp(ReadInt(SlotBox.Text, 0), 0, 31);
        return target;
    }

    private static int ReadInt(string text, int fallback) => int.TryParse(text, out var value) ? value : fallback;

    private void ProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PortBox is null || ProtocolBox.SelectedItem is not DeviceProtocol protocol) return;
        if (protocol == DeviceProtocol.AllenBradley && (PortBox.Text == "502" || PortBox.Text == "102")) PortBox.Text = "44818";
        else if (protocol != DeviceProtocol.AllenBradley && PortBox.Text == "44818") PortBox.Text = "502";
    }

    private void PlcProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlcPortBox is null) return;
        var label = (PlcProtocolBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (label == "Allen-Bradley" && (PlcPortBox.Text == "102" || PlcPortBox.Text == "502")) PlcPortBox.Text = "44818";
        else if (label != "Allen-Bradley" && PlcPortBox.Text == "44818") PlcPortBox.Text = label == "Siemens S7" ? "102" : "502";
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        try
        {
            if (!_sessions.TryGetValue(device.Id, out var session))
            {
                session = ProtocolSessionFactory.Create(device);
                _sessions[device.Id] = session;
            }
            var result = await session.ConnectAsync();
            device.IsConnected = result.IsSuccess && session.Connected;
            if (device.IsConnected) { AddLog($"{device.Name} 已连接。", "OK"); _isPolling = true; }
            else AddError($"{device.Name} 连接失败：{result.Error}");
            UpdateCounters();
        }
        catch (Exception ex) { AddError($"创建连接失败：{ex.Message}"); }
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        if (_sessions.TryGetValue(device.Id, out var session))
        {
            await session.DisconnectAsync();
            session.Dispose();
            _sessions.Remove(device.Id);
        }
        device.IsConnected = false;
        AddLog($"{device.Name} 已断开。", "INFO");
        UpdateCounters();
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isPolling) return;
        foreach (var device in Devices.Where(d => d.IsConnected && _sessions.ContainsKey(d.Id)))
        {
            var session = _sessions[device.Id];
            foreach (var tag in device.Tags.Where(t => t.PollEnabled)) await ReadTagAsync(device, session, tag, false);
        }
    }

    private async void ReadSelectedTag_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelected(out var device, out var tag)) return;
        if (!_sessions.TryGetValue(device.Id, out var session)) { AddError("请先连接设备。", false); return; }
        await ReadTagAsync(device, session, tag, true);
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device || !_sessions.TryGetValue(device.Id, out var session)) { AddError("请先连接设备。", false); return; }
        foreach (var tag in device.Tags.Where(t => t.PollEnabled)) await ReadTagAsync(device, session, tag, true);
    }

    private async Task ReadTagAsync(DeviceProfile device, IProtocolSession session, TagPoint tag, bool verbose)
    {
        var result = await session.ReadAsync(tag);
        _frameCount++;
        if (result.IsSuccess)
        {
            tag.Value = FormatValue(result.Value);
            tag.Quality = "Good";
            tag.LastUpdated = DateTime.Now;
            if (verbose) AddLog($"读取 {device.Name}/{tag.Name} = {tag.Value} ({result.ElapsedMs:0.0} ms)", "READ");
        }
        else
        {
            tag.Quality = "Bad";
            _alertCount++;
            if (verbose) AddError($"读取 {tag.Name} 失败：{result.Error}", false);
        }
        UpdateCounters();
    }

    private async void WriteSelectedTag_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelected(out var device, out var tag)) return;
        if (string.IsNullOrWhiteSpace(tag.WriteValue)) { AddError("请先填写写入值。", false); return; }
        if (!_sessions.TryGetValue(device.Id, out var session)) { AddError("请先连接设备。", false); return; }
        var result = await session.WriteAsync(tag, tag.WriteValue);
        _frameCount++;
        if (result.IsSuccess) { tag.Value = tag.WriteValue; tag.Quality = "Good"; tag.LastUpdated = DateTime.Now; AddLog($"写入 {device.Name}/{tag.Name} = {tag.WriteValue}", "WRITE"); }
        else { _alertCount++; AddError($"写入 {tag.Name} 失败：{result.Error}", false); }
        UpdateCounters();
    }

    private bool TryGetSelected(out DeviceProfile device, out TagPoint tag)
    {
        device = null!; tag = null!;
        if (DeviceList.SelectedItem is not DeviceProfile selected || TagGrid.SelectedItem is not TagPoint selectedTag) { AddError("请选择设备和点位。", false); return false; }
        device = selected; tag = selectedTag; return true;
    }

    private void AddTag_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        var tag = new TagPoint { Name = $"点位 {device.Tags.Count + 1}", Station = device.Station };
        device.Tags.Add(tag); VisibleTags.Add(tag); TagGrid.SelectedItem = tag; TagGrid.ScrollIntoView(tag); AddLog($"已添加点位 {tag.Name}。", "INFO");
    }

    private void RemoveTag_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device || TagGrid.SelectedItem is not TagPoint tag) return;
        device.Tags.Remove(tag); VisibleTags.Remove(tag); AddLog($"已移除点位 {tag.Name}。", "INFO"); UpdateCounters();
    }

    private void NewDevice_Click(object sender, RoutedEventArgs e)
    {
        _editingDevice = null;
        DeviceList.SelectedItem = null;
        DeviceNameBox.Text = "新设备"; ProtocolBox.SelectedItem = DeviceProtocol.ModbusTcp; HostBox.Text = "127.0.0.1"; PortBox.Text = "502"; SerialPortBox.Text = "COM1"; BaudRateBox.Text = "9600"; StationBox.Text = "1"; TimeoutBox.Text = "1500"; RackBox.Text = "0"; SlotBox.Text = "0";
        SelectedDeviceTitle.Text = "新设备"; SelectedDeviceSubtitle.Text = "填写连接参数并应用配置"; WorkspaceTabs.SelectedIndex = 2;
    }

    private void ApplyDevice_Click(object sender, RoutedEventArgs e)
    {
        var device = ReadEditor(_editingDevice);
        if (_editingDevice is null)
        {
            device.Tags.Add(new TagPoint { Name = "寄存器 0", Address = "0", Station = device.Station, DataType = TagDataType.UInt16, FunctionCode = 3 });
            Devices.Add(device); DeviceList.SelectedItem = device;
        }
        else PopulateEditor(device);
        _configStore.Save(Devices); AddLog($"已应用设备配置：{device.Name}。", "INFO"); UpdateCounters();
    }

    private void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        if (_sessions.TryGetValue(device.Id, out var session)) { session.Dispose(); _sessions.Remove(device.Id); }
        Devices.Remove(device); VisibleTags.Clear(); AddLog($"已移除设备：{device.Name}。", "INFO"); UpdateCounters();
    }

    private void SaveConfig_Click(object sender, RoutedEventArgs e) { _configStore.Save(Devices); AddLog("设备和点位配置已保存到本机。", "OK"); }

    private async void SendRaw_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device || !_sessions.TryGetValue(device.Id, out var session)) { AddError("请先连接设备。", false); return; }
        try
        {
            var payload = RawRequestBox.Text.Split(new[] { ' ', ',', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Select(x => Convert.ToByte(x, 16)).ToArray();
            var result = await session.SendRawAsync(payload);
            _frameCount++;
            if (result.IsSuccess) { RawResponseBox.Text = result.Response ?? (result.Value is byte[] bytes ? BitConverter.ToString(bytes).Replace('-', ' ') : FormatValue(result.Value)); RawMetaText.Text = $"耗时 {result.ElapsedMs:0.0} ms"; AddLog($"原始报文已发送：{RawRequestBox.Text} → {RawResponseBox.Text}", "FRAME"); }
            else { _alertCount++; AddError($"原始报文失败：{result.Error}", false); }
            UpdateCounters();
        }
        catch (Exception ex) { AddError($"HEX 格式错误：{ex.Message}"); }
    }

    private void DeviceSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = DeviceSearchBox.Text.Trim();
        DeviceList.ItemsSource = string.IsNullOrWhiteSpace(query) ? Devices : Devices.Where(d => d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || d.ProtocolLabel.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void DashboardNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 0;
    private void DeviceNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 2;
    private void TagNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 1;
    private void FrameNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 3;
    private void PlcNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 4;
    private void MqttNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 5;
    private void NetworkNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 6;
    private void SystemNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 7;
    private void SerialNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 8;
    private void TcpNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 9;
    private void ModbusNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 1;
    private void MonitorNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 1;
    private void SimulatorNav_Click(object sender, RoutedEventArgs e) => WorkspaceTabs.SelectedIndex = 10;

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _darkTheme = !_darkTheme;
        Background = _darkTheme ? System.Windows.Media.Brushes.Gainsboro : (System.Windows.Media.Brush)FindResource("BackgroundBrush");
        AddLog(_darkTheme ? "已切换到备用灰色显示。" : "已切换到浅色显示。", "INFO");
    }

    private DeviceProtocol SelectedPlcProtocol()
    {
        var label = (PlcProtocolBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        return label switch { "Mitsubishi MC" => DeviceProtocol.MitsubishiMc, "Omron FINS" => DeviceProtocol.OmronFins, "Allen-Bradley" => DeviceProtocol.AllenBradley, _ => DeviceProtocol.SiemensS7 };
    }

    private TagDataType SelectedPlcDataType()
    {
        var label = (PlcDataTypeBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        return Enum.TryParse<TagDataType>(label, out var type) ? type : TagDataType.UInt16;
    }

    private async void PlcConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _plcPageSession?.Dispose();
            _plcPageProfile = new DeviceProfile
            {
                Name = "PLC 调试会话", Protocol = SelectedPlcProtocol(), Host = PlcHostBox.Text.Trim(),
                Port = ReadInt(PlcPortBox.Text, SelectedPlcProtocol() == DeviceProtocol.AllenBradley ? 44818 : 102), Timeout = ReadInt(PlcTimeoutBox.Text, 2000),
                Rack = (byte)Math.Clamp(ReadInt(PlcRackBox.Text, 0), 0, 7), Slot = (byte)Math.Clamp(ReadInt(PlcSlotBox.Text, 1), 0, 31)
            };
            _plcPageSession = ProtocolSessionFactory.Create(_plcPageProfile);
            var result = await _plcPageSession.ConnectAsync();
            PlcStatusText.Text = result.IsSuccess ? $"已连接 · {_plcPageProfile.ProtocolLabel} {_plcPageProfile.Host}:{_plcPageProfile.Port}" : $"连接失败：{result.Error}";
            PlcStatusText.Foreground = result.IsSuccess ? System.Windows.Media.Brushes.ForestGreen : System.Windows.Media.Brushes.IndianRed;
            AddLog(PlcStatusText.Text, result.IsSuccess ? "OK" : "WARN");
        }
        catch (Exception ex) { PlcStatusText.Text = $"连接失败：{ex.Message}"; AddError(PlcStatusText.Text); }
    }

    private async void PlcDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null) return;
        await _plcPageSession.DisconnectAsync();
        _plcPageSession.Dispose(); _plcPageSession = null; _plcPageProfile = null;
        PlcStatusText.Text = "未连接"; PlcStatusText.Foreground = System.Windows.Media.Brushes.Gray;
    }

    private async void PlcRead_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null || !_plcPageSession.Connected) { PlcValueStatusText.Text = "请先连接 PLC"; return; }
        var tag = new TagPoint { Name = "PLC 地址", Address = PlcAddressBox.Text.Trim(), DataType = SelectedPlcDataType() };
        var result = await _plcPageSession.ReadAsync(tag);
        PlcValueStatusText.Text = result.IsSuccess ? $"读取成功：{FormatValue(result.Value)} · {result.ElapsedMs:0.0} ms" : $"读取失败：{result.Error}";
        if (result.IsSuccess) PlcValueBox.Text = FormatValue(result.Value);
        AddLog(PlcValueStatusText.Text, result.IsSuccess ? "READ" : "WARN");
    }

    private async void PlcWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null || !_plcPageSession.Connected) { PlcValueStatusText.Text = "请先连接 PLC"; return; }
        var tag = new TagPoint { Name = "PLC 地址", Address = PlcAddressBox.Text.Trim(), DataType = SelectedPlcDataType() };
        var result = await _plcPageSession.WriteAsync(tag, PlcValueBox.Text.Trim());
        PlcValueStatusText.Text = result.IsSuccess ? "写入成功" : $"写入失败：{result.Error}";
        AddLog(PlcValueStatusText.Text, result.IsSuccess ? "WRITE" : "WARN");
    }

    private void EnsureMqttClient()
    {
        if (_mqttClient is not null) return;
        _mqttClient = new MqttFactory().CreateMqttClient();
        _mqttClient.ApplicationMessageReceivedAsync += e =>
        {
            var line = $"{DateTime.Now:HH:mm:ss}  {e.ApplicationMessage.Topic}  {e.ApplicationMessage.ConvertPayloadToString()}";
            Dispatcher.Invoke(() => MqttMessageList.Items.Insert(0, line));
            return Task.CompletedTask;
        };
    }

    private async void MqttConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureMqttClient();
            var builder = new MqttClientOptionsBuilder().WithClientId(string.IsNullOrWhiteSpace(MqttClientIdBox.Text) ? $"IoTWorkbench-{Guid.NewGuid():N}" : MqttClientIdBox.Text.Trim())
                .WithTcpServer(MqttHostBox.Text.Trim(), ReadInt(MqttPortBox.Text, 1883));
            if (!string.IsNullOrWhiteSpace(MqttUserBox.Text)) builder.WithCredentials(MqttUserBox.Text.Trim(), MqttPasswordBox.Password);
            var result = await _mqttClient!.ConnectAsync(builder.Build());
            _mqttConnected = result.ResultCode == MqttClientConnectResultCode.Success;
            MqttStatusText.Text = _mqttConnected ? $"已连接 · {MqttHostBox.Text}:{MqttPortBox.Text}" : $"连接失败：{result.ResultCode}";
            AddLog(MqttStatusText.Text, _mqttConnected ? "OK" : "WARN");
        }
        catch (Exception ex) { _mqttConnected = false; MqttStatusText.Text = $"连接失败：{ex.Message}"; AddError(MqttStatusText.Text); }
    }

    private async void MqttDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected == true) await _mqttClient.DisconnectAsync();
        _mqttConnected = false; MqttStatusText.Text = "未连接";
    }

    private async void MqttSubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        var topic = MqttSubscribeTopicBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(topic)) return;
        await _mqttClient.SubscribeAsync(new MqttTopicFilterBuilder().WithTopic(topic).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce).Build());
        MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已订阅 {topic}");
    }

    private async void MqttUnsubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        await _mqttClient.UnsubscribeAsync(MqttSubscribeTopicBox.Text.Trim());
        MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已取消订阅 {MqttSubscribeTopicBox.Text.Trim()}");
    }

    private async void MqttPublish_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        var message = new MqttApplicationMessageBuilder().WithTopic(MqttPublishTopicBox.Text.Trim()).WithPayload(MqttPayloadBox.Text).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce).Build();
        await _mqttClient.PublishAsync(message);
        MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已发布 {MqttPublishTopicBox.Text.Trim()}");
    }

    private void LoadNetworkInterfaces()
    {
        NetworkInterfaceBox.Items.Clear();
        NetworkInterfaceBox.Items.Add("所有可用网卡");
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            NetworkInterfaceBox.Items.Add(nic.Name);
        NetworkInterfaceBox.SelectedIndex = 0;
    }

    private static string? GetLocalIpv4(NetworkInterface nic) => nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();

    private async void SearchNetwork_Click(object sender, RoutedEventArgs e)
    {
        NetworkDevices.Clear(); NetworkStatusText.Text = "正在搜索局域网…";
        var selected = NetworkInterfaceBox.SelectedItem?.ToString();
        var adapters = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && (selected == "所有可用网卡" || n.Name == selected)).ToList();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var nic in adapters)
        {
            var ip = GetLocalIpv4(nic);
            if (ip is null) continue;
            var parts = ip.Split('.');
            if (parts.Length != 4) continue;
            for (var host = 1; host < 255; host++) targets.Add($"{parts[0]}.{parts[1]}.{parts[2]}.{host}");
        }
        using var gate = new SemaphoreSlim(48);
        var found = new System.Collections.Concurrent.ConcurrentBag<NetworkDeviceRow>();
        await Task.WhenAll(targets.Select(async ip =>
        {
            await gate.WaitAsync();
            try
            {
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(ip, 250);
                if (reply.Status == IPStatus.Success) found.Add(new NetworkDeviceRow { Name = ip == "127.0.0.1" ? "本机" : ip, IpAddress = ip, Port = "—", Mode = "IP 设备", Status = "在线", FoundAt = DateTime.Now.ToString("HH:mm:ss") });
            }
            catch { }
            finally { gate.Release(); }
        }));
        foreach (var row in found.OrderBy(r => r.IpAddress, StringComparer.OrdinalIgnoreCase)) NetworkDevices.Add(row);
        NetworkStatusText.Text = $"发现 {NetworkDevices.Count} 台可达设备";
        AddLog(NetworkStatusText.Text, "INFO");
    }

    private async void QueryNetwork_Click(object sender, RoutedEventArgs e)
    {
        var ip = NetworkIpBox.Text.Trim();
        if (!IPAddress.TryParse(ip, out _)) { NetworkStatusText.Text = "请输入有效 IP 地址"; return; }
        NetworkStatusText.Text = "正在查询…";
        try
        {
            using var ping = new Ping(); var reply = await ping.SendPingAsync(ip, ReadInt(NetworkTimeoutBox.Text, 2000));
            if (reply.Status == IPStatus.Success)
            {
                var row = new NetworkDeviceRow { Name = ip, IpAddress = ip, Port = "—", Mode = "IP 设备", Status = "在线", FoundAt = DateTime.Now.ToString("HH:mm:ss") };
                var existing = NetworkDevices.FirstOrDefault(r => r.IpAddress == ip); if (existing is not null) NetworkDevices.Remove(existing); NetworkDevices.Insert(0, row);
                NetworkStatusText.Text = $"在线 · 往返 {reply.RoundtripTime} ms";
            }
            else NetworkStatusText.Text = $"无响应 · {reply.Status}";
        }
        catch (Exception ex) { NetworkStatusText.Text = $"查询失败：{ex.Message}"; }
    }

    private async void RefreshNetwork_Click(object sender, RoutedEventArgs e) => await QuerySelectedNetworkAsync();
    private async Task QuerySelectedNetworkAsync()
    {
        if (NetworkGrid.SelectedItem is not NetworkDeviceRow row) { NetworkStatusText.Text = "请先选择设备"; return; }
        NetworkIpBox.Text = row.IpAddress; QueryNetwork_Click(this, new RoutedEventArgs()); await Task.CompletedTask;
    }

    private void SaveSystemSettings_Click(object sender, RoutedEventArgs e)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "system-settings.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new { AutoOpenWorkspace = StartupCheckBox.IsChecked == true, EnableHotkeys = HotkeyCheckBox.IsChecked == true }, new JsonSerializerOptions { WriteIndented = true }));
        AddLog("系统设置已保存。", "OK");
    }

    private void ConnectCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) { SerialPageStatusText.Text = "请先在实时监视页选择设备"; return; }
        if (WorkspaceTabs.SelectedIndex == 8)
        {
            device.Protocol = DeviceProtocol.ModbusRtu; device.SerialPort = SerialPagePortBox.Text.Trim();
            device.BaudRate = ReadInt((SerialPageBaudBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "9600", 9600);
            SerialPageStatusText.Text = $"正在连接 {device.SerialPort} …"; ConnectButton_Click(sender, e);
        }
        else
        {
            device.Protocol = DeviceProtocol.ModbusTcp; device.Host = TcpPageHostBox.Text.Trim(); device.Port = ReadInt(TcpPagePortBox.Text, 502);
            TcpPageStatusText.Text = $"正在连接 {device.Host}:{device.Port} …"; ConnectButton_Click(sender, e);
        }
    }

    private void AddSimulator_Click(object sender, RoutedEventArgs e)
    {
        var device = new DeviceProfile { Name = $"模拟设备 {Devices.Count(d => d.Protocol == DeviceProtocol.Simulation) + 1}", Protocol = DeviceProtocol.Simulation };
        device.Tags.Add(new TagPoint { Name = "模拟值", Address = "0", DataType = TagDataType.Float, FunctionCode = 3, Station = 1 });
        Devices.Add(device); _configStore.Save(Devices); AddLog($"已添加 {device.Name}。", "OK"); UpdateCounters();
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "null",
        bool b => b ? "True" : "False",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private void AddLog(string message, string level)
    {
        Logs.Insert(0, $"{DateTime.Now:HH:mm:ss}  {level,-5}  {message}");
        while (Logs.Count > 200) Logs.RemoveAt(Logs.Count - 1);
    }
    private void AddError(string message, bool count = true) { if (count) _alertCount++; AddLog(message, "WARN"); UpdateCounters(); }

    private void UpdateCounters()
    {
        var online = Devices.Count(d => d.IsConnected);
        OnlineCountText.Text = online.ToString(CultureInfo.InvariantCulture);
        TagCountText.Text = Devices.SelectMany(d => d.Tags).Count(t => t.PollEnabled).ToString(CultureInfo.InvariantCulture);
        FrameCountText.Text = _frameCount.ToString(CultureInfo.InvariantCulture);
        AlertCountText.Text = _alertCount.ToString(CultureInfo.InvariantCulture);
        ConnectionStatusText.Text = $"●  {online} 台在线";
        PollStateText.Text = online > 0 ? "轮询运行中" : "轮询已暂停";
        if (online > 0 && !_isPolling) { _isPolling = true; _pollTimer.Start(); }
        if (online == 0) { _isPolling = false; _pollTimer.Stop(); }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _pollTimer.Stop(); _configStore.Save(Devices);
        foreach (var session in _sessions.Values) session.Dispose();
        _plcPageSession?.Dispose();
        if (_mqttClient?.IsConnected == true) _mqttClient.DisconnectAsync().GetAwaiter().GetResult();
        _mqttClient?.Dispose();
    }
}

public sealed class NetworkDeviceRow
{
    public string Name { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public string Port { get; set; } = "—";
    public string Mode { get; set; } = "IP 设备";
    public string Status { get; set; } = "在线";
    public string FoundAt { get; set; } = "";
}
