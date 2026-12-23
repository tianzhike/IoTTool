using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Formatter;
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

    private static readonly (int Port, string Label)[] CommonServicePorts =
    {
        (502, "Modbus TCP"),
        (102, "Siemens S7"),
        (44818, "Allen-Bradley"),
        (5000, "Mitsubishi MC"),
        (9600, "Omron FINS"),
        (1883, "MQTT")
    };

    private static readonly int[] KnownDefaultPorts = { 502, 102, 44818, 5000, 9600 };

    private readonly ConfigStore _configStore = new();
    private readonly SystemSettingsStore _settingsStore = new();
    private readonly SessionManager _sessions = new();
    private readonly ListCollectionView _deviceListView;
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly DispatcherTimer _pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private SystemSettings _settings = new();
    private DeviceProfile? _editingDevice;
    private int _frameCount;
    private int _alertCount;
    private bool _isPolling;
    private IProtocolSession? _plcPageSession;
    private DeviceProfile? _plcPageProfile;
    private IMqttClient? _mqttClient;
    private MqttClientOptions? _mqttConnectOptions;
    private bool _mqttConnected;
    private bool _mqttDesiredConnected;
    private bool _mqttReconnecting;
    private bool _darkTheme;
    private bool _isClosing;
    private CancellationTokenSource? _networkScanCts;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        ProtocolBox.ItemsSource = Enum.GetValues<DeviceProtocol>()
            .Select(p => new ProtocolOption(p, DeviceProfile.GetProtocolLabel(p)))
            .ToList();
        var seriesOptions = new[]
        {
            new SiemensSeriesOption(SiemensSeries.S7_200, "S7-200"),
            new SiemensSeriesOption(SiemensSeries.S7_200Smart, "S7-200 Smart"),
            new SiemensSeriesOption(SiemensSeries.S7_300, "S7-300"),
            new SiemensSeriesOption(SiemensSeries.S7_400, "S7-400"),
            new SiemensSeriesOption(SiemensSeries.S7_1200, "S7-1200"),
            new SiemensSeriesOption(SiemensSeries.S7_1500, "S7-1500")
        };
        SiemensSeriesBox.ItemsSource = seriesOptions;
        PlcSiemensSeriesBox.ItemsSource = seriesOptions;
        PlcSiemensSeriesBox.SelectedItem = seriesOptions.First(o => o.Value == SiemensSeries.S7_1200);
        DataBitsBox.ItemsSource = new[] { 8, 7 };
        ParityBox.ItemsSource = Enum.GetValues<SerialParity>();
        SerialPageDataBitsBox.ItemsSource = new[] { 8, 7 };
        SerialPageParityBox.ItemsSource = Enum.GetValues<SerialParity>();
        SerialPageBaudBox.ItemsSource = new[] { "4800", "9600", "19200", "38400", "57600", "115200" };
        SerialPageBaudBox.Text = "9600";
        DataBitsBox.SelectedItem = 8;
        ParityBox.SelectedItem = SerialParity.None;
        SerialPageDataBitsBox.SelectedItem = 8;
        SerialPageParityBox.SelectedItem = SerialParity.None;
        NetworkGrid.ItemsSource = NetworkDevices;
        _deviceListView = new ListCollectionView(Devices);
        DeviceList.ItemsSource = _deviceListView;
        LoadNetworkInterfaces();
        Devices.CollectionChanged += (_, _) => UpdateCounters();
        _pollTimer.Tick += PollTimer_Tick;

        _settings = _settingsStore.Load();
        if (_settingsStore.LastError is not null) AddLog(_settingsStore.LastError, "WARN");
        StartupCheckBox.IsChecked = _settings.AutoOpenWorkspace;
        HotkeyCheckBox.IsChecked = _settings.EnableHotkeys;
        _darkTheme = _settings.DarkTheme;
        ApplyTheme();

        foreach (var device in _configStore.Load()) Devices.Add(device);
        if (_configStore.LastError is not null) AddLog(_configStore.LastError, "WARN");

        FrameDeviceBox.ItemsSource = Devices;
        if (Devices.Count > 0) DeviceList.SelectedIndex = 0;
        if (Devices.Count > 0) FrameDeviceBox.SelectedIndex = 0;

        AddLog("工作区已加载，模拟设备可直接连接演示。", "INFO");
        UpdateCounters();
        WorkspaceTabs.SelectedIndex = _settings.AutoOpenWorkspace
            ? Math.Clamp(_settings.LastWorkspaceIndex, 0, WorkspaceTabs.Items.Count - 1)
            : 0;
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        _editingDevice = device;
        UpdateDeviceHeader(device);
        PopulateEditor(device);
        if (FrameDeviceBox is not null) FrameDeviceBox.SelectedItem = device;
        VisibleTags.Clear();
        foreach (var tag in device.Tags) VisibleTags.Add(tag);
        UpdateCounters();
    }

    private void UpdateDeviceHeader(DeviceProfile device)
    {
        SelectedDeviceTitle.Text = device.Name;
        SelectedDeviceSubtitle.Text = $"{device.ProtocolLabel} · {device.Host}:{device.Port}";
    }

    private void PopulateEditor(DeviceProfile device)
    {
        DeviceNameBox.Text = device.Name;
        ProtocolBox.SelectedItem = FindProtocolOption(device.Protocol);
        HostBox.Text = device.Host;
        PortBox.Text = device.Port.ToString(CultureInfo.InvariantCulture);
        SerialPortBox.Text = device.SerialPort;
        BaudRateBox.Text = device.BaudRate.ToString(CultureInfo.InvariantCulture);
        DataBitsBox.SelectedItem = device.DataBits is 7 or 8 ? device.DataBits : 8;
        ParityBox.SelectedItem = device.Parity;
        SiemensSeriesBox.SelectedItem = SiemensSeriesBox.Items.OfType<SiemensSeriesOption>().FirstOrDefault(o => o.Value == device.SiemensSeries);
        StationBox.Text = device.Station.ToString(CultureInfo.InvariantCulture);
        TimeoutBox.Text = device.Timeout.ToString(CultureInfo.InvariantCulture);
        RackBox.Text = device.Rack.ToString(CultureInfo.InvariantCulture);
        SlotBox.Text = device.Slot.ToString(CultureInfo.InvariantCulture);

        SerialPagePortBox.Text = device.SerialPort;
        SerialPageDataBitsBox.SelectedItem = device.DataBits is 7 or 8 ? device.DataBits : 8;
        SerialPageParityBox.SelectedItem = device.Parity;
        SerialPageBaudBox.Text = device.BaudRate.ToString(CultureInfo.InvariantCulture);
        if (device.Protocol is DeviceProtocol.ModbusTcp or DeviceProtocol.ModbusRtuOverTcp)
        {
            TcpPageHostBox.Text = device.Host;
            TcpPagePortBox.Text = device.Port.ToString(CultureInfo.InvariantCulture);
        }
    }

    private DeviceProfile ReadEditor(DeviceProfile? target = null)
    {
        target ??= new DeviceProfile();
        target.Name = string.IsNullOrWhiteSpace(DeviceNameBox.Text) ? "未命名设备" : DeviceNameBox.Text.Trim();
        target.Protocol = ProtocolBox.SelectedItem is ProtocolOption protocolOption ? protocolOption.Value : DeviceProtocol.ModbusTcp;
        target.Host = string.IsNullOrWhiteSpace(HostBox.Text) ? "127.0.0.1" : HostBox.Text.Trim();
        target.Port = Math.Clamp(ReadInt(PortBox.Text, 502), 1, 65535);
        target.SerialPort = string.IsNullOrWhiteSpace(SerialPortBox.Text) ? "COM1" : SerialPortBox.Text.Trim();
        target.BaudRate = Math.Clamp(ReadInt(BaudRateBox.Text, 9600), 300, 921600);
        target.DataBits = DataBitsBox.SelectedItem is int bits && bits is 7 or 8 ? bits : 8;
        target.Parity = ParityBox.SelectedItem is SerialParity parity ? parity : SerialParity.None;
        target.SiemensSeries = SiemensSeriesBox.SelectedItem is SiemensSeriesOption seriesOption ? seriesOption.Value : SiemensSeries.S7_1200;
        target.Station = (byte)Math.Clamp(ReadInt(StationBox.Text, 1), 1, 247);
        target.Timeout = Math.Clamp(ReadInt(TimeoutBox.Text, 1500), 100, 60000);
        target.Rack = (byte)Math.Clamp(ReadInt(RackBox.Text, 0), 0, 7);
        target.Slot = (byte)Math.Clamp(ReadInt(SlotBox.Text, 0), 0, 31);
        return target;
    }

    private static int ReadInt(string? text, int fallback) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static int DefaultPortFor(DeviceProtocol protocol) => protocol switch
    {
        DeviceProtocol.SiemensS7 => 102,
        DeviceProtocol.MitsubishiMc => 5000,
        DeviceProtocol.OmronFins => 9600,
        DeviceProtocol.AllenBradley => 44818,
        DeviceProtocol.ModbusTcp or DeviceProtocol.ModbusRtuOverTcp => 502,
        _ => 0
    };

    private ProtocolOption? FindProtocolOption(DeviceProtocol protocol) =>
        ProtocolBox.Items.OfType<ProtocolOption>().FirstOrDefault(o => o.Value == protocol);

    private void ProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PortBox is null || ProtocolBox.SelectedItem is not ProtocolOption option) return;
        var target = DefaultPortFor(option.Value);
        if (target <= 0) return;
        var current = ReadInt(PortBox.Text, 0);
        if (KnownDefaultPorts.Contains(current))
            PortBox.Text = target.ToString(CultureInfo.InvariantCulture);
    }

    private void PlcProtocolBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PlcPortBox is null) return;
        var label = (PlcProtocolBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        var target = label switch
        {
            "Siemens S7" => 102,
            "Mitsubishi MC" => 5000,
            "Omron FINS" => 9600,
            "Allen-Bradley" => 44818,
            _ => 0
        };
        if (target <= 0) return;
        var current = ReadInt(PlcPortBox.Text, 0);
        if (KnownDefaultPorts.Contains(current))
            PlcPortBox.Text = target.ToString(CultureInfo.InvariantCulture);
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        await ConnectDeviceAsync(device);
    }

    private async Task ConnectDeviceAsync(DeviceProfile device)
    {
        try
        {
            var result = await _sessions.ConnectAsync(device);
            device.IsConnected = result.IsSuccess;
            if (device.IsConnected)
            {
                AddLog($"{device.Name} 已连接。", "OK");
                _isPolling = true;
            }
            else
            {
                AddError($"{device.Name} 连接失败：{result.Error ?? "未知错误"}");
            }
            UpdateCounters();
        }
        catch (Exception ex)
        {
            device.IsConnected = false;
            AddError($"创建连接失败：{ex.Message}");
            UpdateCounters();
        }
    }

    private async void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        await _sessions.DisconnectAsync(device.Id);
        device.IsConnected = false;
        AddLog($"{device.Name} 已断开。", "INFO");
        UpdateCounters();
    }

    private async void PollTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isPolling) return;
        if (!_pollGate.Wait(0)) return;
        try
        {
            foreach (var device in Devices.Where(d => d.IsConnected).ToList())
            {
                if (!_sessions.TryGet(device.Id, out var session) || !session.Connected)
                {
                    device.IsConnected = false;
                    continue;
                }
                foreach (var tag in device.Tags.Where(t => t.PollEnabled).ToList())
                {
                    await ReadTagAsync(device, session, tag, false);
                }
            }
        }
        catch (Exception ex)
        {
            AddLog($"轮询异常：{ex.Message}", "WARN");
        }
        finally
        {
            _pollGate.Release();
            UpdateCounters();
        }
    }

    private async void ReadSelectedTag_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetSelected(out var device, out var tag)) return;
        if (!_sessions.TryGet(device.Id, out var session)) { AddError("请先连接设备。", false); return; }
        await ReadTagAsync(device, session, tag, true);
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device || !_sessions.TryGet(device.Id, out var session))
        {
            AddError("请先连接设备。", false);
            return;
        }
        foreach (var tag in device.Tags.Where(t => t.PollEnabled).ToList())
            await ReadTagAsync(device, session, tag, true);
    }

    private async Task ReadTagAsync(DeviceProfile device, IProtocolSession session, TagPoint tag, bool verbose)
    {
        SessionResult result;
        try
        {
            result = await session.ReadAsync(tag);
        }
        catch (Exception ex)
        {
            result = new SessionResult(false, Error: ex.Message);
        }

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
        if (!_sessions.TryGet(device.Id, out var session)) { AddError("请先连接设备。", false); return; }

        SessionResult result;
        try
        {
            result = await session.WriteAsync(tag, tag.WriteValue);
        }
        catch (Exception ex)
        {
            result = new SessionResult(false, Error: ex.Message);
        }

        _frameCount++;
        if (result.IsSuccess)
        {
            tag.Value = result.Value is not null ? FormatValue(result.Value) : tag.WriteValue;
            tag.Quality = "Good";
            tag.LastUpdated = DateTime.Now;
            AddLog($"写入 {device.Name}/{tag.Name} = {tag.WriteValue}", "WRITE");
        }
        else
        {
            _alertCount++;
            AddError($"写入 {tag.Name} 失败：{result.Error}", false);
        }
        UpdateCounters();
    }

    private bool TryGetSelected(out DeviceProfile device, out TagPoint tag)
    {
        device = null!;
        tag = null!;
        if (DeviceList.SelectedItem is not DeviceProfile selected || TagGrid.SelectedItem is not TagPoint selectedTag)
        {
            AddError("请选择设备和点位。", false);
            return false;
        }
        device = selected;
        tag = selectedTag;
        return true;
    }

    private void AddTag_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        var tag = new TagPoint { Name = $"点位 {device.Tags.Count + 1}", Station = device.Station };
        device.Tags.Add(tag);
        VisibleTags.Add(tag);
        TagGrid.SelectedItem = tag;
        TagGrid.ScrollIntoView(tag);
        AddLog($"已添加点位 {tag.Name}。", "INFO");
        UpdateCounters();
    }

    private void RemoveTag_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device || TagGrid.SelectedItem is not TagPoint tag) return;
        device.Tags.Remove(tag);
        VisibleTags.Remove(tag);
        AddLog($"已移除点位 {tag.Name}。", "INFO");
        UpdateCounters();
    }

    private void NewDevice_Click(object sender, RoutedEventArgs e)
    {
        _editingDevice = null;
        DeviceList.SelectedItem = null;
        DeviceNameBox.Text = "新设备";
        ProtocolBox.SelectedItem = FindProtocolOption(DeviceProtocol.ModbusTcp);
        HostBox.Text = "127.0.0.1";
        PortBox.Text = "502";
        SerialPortBox.Text = "COM1";
        BaudRateBox.Text = "9600";
        DataBitsBox.SelectedItem = 8;
        ParityBox.SelectedItem = SerialParity.None;
        SiemensSeriesBox.SelectedItem = SiemensSeriesBox.Items.OfType<SiemensSeriesOption>().FirstOrDefault(o => o.Value == SiemensSeries.S7_1200);
        StationBox.Text = "1";
        TimeoutBox.Text = "1500";
        RackBox.Text = "0";
        SlotBox.Text = "0";
        SelectedDeviceTitle.Text = "新设备";
        SelectedDeviceSubtitle.Text = "填写连接参数并应用配置";
        WorkspaceTabs.SelectedIndex = 2;
    }

    private void ApplyDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_editingDevice is not null)
        {
            var device = _editingDevice;
            ReadEditor(device);
            _sessions.Invalidate(device.Id);
            device.IsConnected = false;
            PopulateEditor(device);
            UpdateDeviceHeader(device);
            SaveConfig();
            AddLog($"已应用设备配置：{device.Name}。连接参数变更后已重置会话，请重新连接。", "INFO");
        }
        else
        {
            var device = ReadEditor();
            device.Tags.Add(new TagPoint { Name = "寄存器 0", Address = "0", Station = device.Station, DataType = TagDataType.UInt16, FunctionCode = 3 });
            Devices.Add(device);
            DeviceList.SelectedItem = device;
            if (FrameDeviceBox.SelectedItem is null) FrameDeviceBox.SelectedItem = device;
            SaveConfig();
            AddLog($"已应用设备配置：{device.Name}。", "INFO");
        }
        UpdateCounters();
    }

    private void RemoveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device) return;
        _sessions.Invalidate(device.Id);
        device.IsConnected = false;
        Devices.Remove(device);
        VisibleTags.Clear();
        if (FrameDeviceBox.SelectedItem == device) FrameDeviceBox.SelectedIndex = Devices.Count > 0 ? 0 : -1;
        _editingDevice = null;
        SelectedDeviceTitle.Text = "选择一个设备";
        SelectedDeviceSubtitle.Text = "连接后可读取点位数据";
        AddLog($"已移除设备：{device.Name}。", "INFO");
        UpdateCounters();
    }

    private bool SaveConfig()
    {
        try
        {
            _configStore.Save(Devices);
            return true;
        }
        catch (Exception ex)
        {
            AddError($"保存配置失败：{ex.Message}");
            return false;
        }
    }

    private void SaveConfig_Click(object sender, RoutedEventArgs e)
    {
        if (SaveConfig()) AddLog($"设备和点位配置已保存：{_configStore.ConfigPath}", "OK");
    }

    private async void SendRaw_Click(object sender, RoutedEventArgs e)
    {
        var device = FrameDeviceBox.SelectedItem as DeviceProfile ?? DeviceList.SelectedItem as DeviceProfile;
        if (device is null || !_sessions.TryGet(device.Id, out var session))
        {
            AddError("请选择已连接的设备并先建立连接。", false);
            return;
        }
        try
        {
            var payload = RawRequestBox.Text
                .Split(new[] { ' ', ',', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => Convert.ToByte(x, 16))
                .ToArray();
            var result = await session.SendRawAsync(payload);
            _frameCount++;
            if (result.IsSuccess)
            {
                RawResponseBox.Text = result.Response ?? (result.Value is byte[] bytes
                    ? BitConverter.ToString(bytes).Replace('-', ' ')
                    : FormatValue(result.Value));
                RawMetaText.Text = $"耗时 {result.ElapsedMs:0.0} ms";
                AddLog($"原始报文已发送：{RawRequestBox.Text} → {RawResponseBox.Text}", "FRAME");
            }
            else
            {
                _alertCount++;
                AddError($"原始报文失败：{result.Error}", false);
            }
            UpdateCounters();
        }
        catch (Exception ex)
        {
            AddError($"HEX 格式错误：{ex.Message}");
        }
    }

    private void DeviceSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = DeviceSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _deviceListView.Filter = null;
        }
        else
        {
            _deviceListView.Filter = o => o is DeviceProfile d &&
                (d.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 d.ProtocolLabel.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        _deviceListView.Refresh();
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
        _settings.DarkTheme = _darkTheme;
        ApplyTheme();
        AddLog(_darkTheme ? "已切换到深色主题。" : "已切换到浅色主题。", "INFO");
    }

    private void ApplyTheme()
    {
        var resources = Application.Current.Resources;
        void SetBrush(string key, string color) =>
            resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)!);

        if (_darkTheme)
        {
            SetBrush("BackgroundBrush", "#0F171F");
            SetBrush("CardBrush", "#18242F");
            SetBrush("SubtleBrush", "#202F3D");
            SetBrush("TextBrush", "#E6EDF3");
            SetBrush("MutedBrush", "#93A4B5");
            SetBrush("AccentBrush", "#2DD4BF");
            SetBrush("SidebarBrush", "#0A1219");
            SetBrush("BorderBrush", "#2C3D4D");
            SetBrush("InputBrush", "#1E2C39");
            SetBrush("LinkBrush", "#6EA8FF");
            SetBrush("PillBrush", "#1B3A36");
            SetBrush("HoverBrush", "#3A5568");
        }
        else
        {
            SetBrush("BackgroundBrush", "#F2F5F8");
            SetBrush("CardBrush", "#FFFFFF");
            SetBrush("SubtleBrush", "#F8F9FC");
            SetBrush("TextBrush", "#1B2430");
            SetBrush("MutedBrush", "#7A8594");
            SetBrush("AccentBrush", "#0C9F91");
            SetBrush("SidebarBrush", "#142638");
            SetBrush("BorderBrush", "#E5EAF1");
            SetBrush("InputBrush", "#FFFFFF");
            SetBrush("LinkBrush", "#2F6BFF");
            SetBrush("PillBrush", "#F0F7F5");
            SetBrush("HoverBrush", "#243C50");
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_settings.EnableHotkeys) return;
        if (e.Key == Key.F1)
        {
            e.Handled = true;
            var help = "IoT 联调中心使用说明\n\n" +
                       "F1：打开帮助\n" +
                       "F3：定位到设备搜索框\n" +
                       "· 在“实时监视”选择设备并连接后，可读写点位或开启轮询。\n" +
                       "· 点位的类型、功能码、站号、长度和轮询开关可在点位表格中直接编辑。\n" +
                       "· “设备配置”修改连接参数后会自动重置该设备的旧会话，请重新连接。\n" +
                       $"· 配置文件位置：{_configStore.ConfigPath}\n" +
                       "· 快捷键可在“系统配置”中关闭。";
            MessageBox.Show(this, help, "IoT 联调中心 · 帮助", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (e.Key == Key.F3)
        {
            e.Handled = true;
            WorkspaceTabs.SelectedIndex = 1;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                DeviceSearchBox.Focus();
                DeviceSearchBox.SelectAll();
            }));
        }
    }

    private void SystemSettingCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (StartupCheckBox is null || HotkeyCheckBox is null) return;
        _settings.AutoOpenWorkspace = StartupCheckBox.IsChecked == true;
        _settings.EnableHotkeys = HotkeyCheckBox.IsChecked == true;
    }

    private void SaveSystemSettings_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoOpenWorkspace = StartupCheckBox.IsChecked == true;
        _settings.EnableHotkeys = HotkeyCheckBox.IsChecked == true;
        _settings.LastWorkspaceIndex = WorkspaceTabs.SelectedIndex;
        _settings.DarkTheme = _darkTheme;
        try
        {
            _settingsStore.Save(_settings);
            AddLog("系统设置已保存。", "OK");
        }
        catch (Exception ex)
        {
            AddError($"保存系统设置失败：{ex.Message}");
        }
    }

    private DeviceProtocol SelectedPlcProtocol()
    {
        var label = (PlcProtocolBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        return label switch
        {
            "Mitsubishi MC" => DeviceProtocol.MitsubishiMc,
            "Omron FINS" => DeviceProtocol.OmronFins,
            "Allen-Bradley" => DeviceProtocol.AllenBradley,
            _ => DeviceProtocol.SiemensS7
        };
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
            _plcPageSession = null;
            var protocol = SelectedPlcProtocol();
            _plcPageProfile = new DeviceProfile
            {
                Name = "PLC 调试会话",
                Protocol = protocol,
                Host = string.IsNullOrWhiteSpace(PlcHostBox.Text) ? "127.0.0.1" : PlcHostBox.Text.Trim(),
                Port = Math.Clamp(ReadInt(PlcPortBox.Text, protocol == DeviceProtocol.AllenBradley ? 44818 : 102), 1, 65535),
                Timeout = Math.Clamp(ReadInt(PlcTimeoutBox.Text, 2000), 100, 60000),
                Rack = (byte)Math.Clamp(ReadInt(PlcRackBox.Text, 0), 0, 7),
                Slot = (byte)Math.Clamp(ReadInt(PlcSlotBox.Text, 1), 0, 31),
                SiemensSeries = PlcSiemensSeriesBox.SelectedItem is SiemensSeriesOption seriesOption ? seriesOption.Value : SiemensSeries.S7_1200
            };
            _plcPageSession = ProtocolSessionFactory.Create(_plcPageProfile);
            var result = await _plcPageSession.ConnectAsync();
            PlcStatusText.Text = result.IsSuccess
                ? $"已连接 · {_plcPageProfile.ProtocolLabel} {_plcPageProfile.Host}:{_plcPageProfile.Port}"
                : $"连接失败：{result.Error}";
            PlcStatusText.Foreground = result.IsSuccess ? Brushes.ForestGreen : Brushes.IndianRed;
            AddLog(PlcStatusText.Text, result.IsSuccess ? "OK" : "WARN");
        }
        catch (Exception ex)
        {
            PlcStatusText.Text = $"连接失败：{ex.Message}";
            AddError(PlcStatusText.Text);
        }
    }

    private async void PlcDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null) return;
        try
        {
            await _plcPageSession.DisconnectAsync();
        }
        catch { }
        _plcPageSession.Dispose();
        _plcPageSession = null;
        _plcPageProfile = null;
        PlcStatusText.Text = "未连接";
        PlcStatusText.Foreground = Brushes.Gray;
    }

    private async void PlcRead_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null || !_plcPageSession.Connected) { PlcValueStatusText.Text = "请先连接 PLC"; return; }
        try
        {
            var tag = new TagPoint { Name = "PLC 地址", Address = PlcAddressBox.Text.Trim(), DataType = SelectedPlcDataType() };
            var result = await _plcPageSession.ReadAsync(tag);
            PlcValueStatusText.Text = result.IsSuccess
                ? $"读取成功：{FormatValue(result.Value)} · {result.ElapsedMs:0.0} ms"
                : $"读取失败：{result.Error}";
            if (result.IsSuccess) PlcValueBox.Text = FormatValue(result.Value);
            AddLog(PlcValueStatusText.Text, result.IsSuccess ? "READ" : "WARN");
        }
        catch (Exception ex)
        {
            PlcValueStatusText.Text = $"读取失败：{ex.Message}";
            AddLog(PlcValueStatusText.Text, "WARN");
        }
    }

    private async void PlcWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_plcPageSession is null || !_plcPageSession.Connected) { PlcValueStatusText.Text = "请先连接 PLC"; return; }
        try
        {
            var tag = new TagPoint { Name = "PLC 地址", Address = PlcAddressBox.Text.Trim(), DataType = SelectedPlcDataType() };
            var result = await _plcPageSession.WriteAsync(tag, PlcValueBox.Text.Trim());
            PlcValueStatusText.Text = result.IsSuccess ? "写入成功" : $"写入失败：{result.Error}";
            AddLog(PlcValueStatusText.Text, result.IsSuccess ? "WRITE" : "WARN");
        }
        catch (Exception ex)
        {
            PlcValueStatusText.Text = $"写入失败：{ex.Message}";
            AddLog(PlcValueStatusText.Text, "WARN");
        }
    }

    private void EnsureMqttClient()
    {
        if (_mqttClient is not null) return;
        _mqttClient = new MqttFactory().CreateMqttClient();
        _mqttClient.ApplicationMessageReceivedAsync += e =>
        {
            var message = e.ApplicationMessage;
            var line = $"{DateTime.Now:HH:mm:ss}  {message.Topic}  {message.ConvertPayloadToString()}";
            _ = Dispatcher.BeginInvoke(new Action(() => MqttMessageList.Items.Insert(0, line)));
            return Task.CompletedTask;
        };
        _mqttClient.DisconnectedAsync += async e =>
        {
            _mqttConnected = false;
            var shouldReconnect = false;
            await Dispatcher.InvokeAsync(() =>
            {
                if (!_mqttDesiredConnected) return;
                MqttStatusText.Text = "连接已断开";
                AddLog("MQTT 连接已断开。", "WARN");
                shouldReconnect = MqttAutoReconnectBox.IsChecked == true && !_isClosing;
            });
            if (!shouldReconnect || !_mqttDesiredConnected || _isClosing) return;
            _ = Dispatcher.BeginInvoke(new Action(async () => await TryMqttReconnectAsync()));
        };
    }

    private MqttClientOptions BuildMqttOptions()
    {
        var host = MqttHostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host)) throw new InvalidOperationException("Broker 地址不能为空。");
        var port = Math.Clamp(ReadInt(MqttPortBox.Text, 1883), 1, 65535);
        var clientId = string.IsNullOrWhiteSpace(MqttClientIdBox.Text)
            ? $"IoTWorkbench-{Guid.NewGuid():N}"
            : MqttClientIdBox.Text.Trim();

        var builder = new MqttClientOptionsBuilder()
            .WithClientId(clientId)
            .WithTcpServer(host, port)
            .WithCleanSession()
            .WithTimeout(TimeSpan.FromSeconds(10))
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));

        var versionLabel = (MqttVersionBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        builder.WithProtocolVersion(versionLabel == "MQTT 5.0" ? MqttProtocolVersion.V500 : MqttProtocolVersion.V311);

        var transport = (MqttTransportBox.SelectedItem as ComboBoxItem)?.Content?.ToString();
        if (string.Equals(transport, "TLS", StringComparison.OrdinalIgnoreCase))
            builder.WithTlsOptions(o => o.UseTls(true));

        if (!string.IsNullOrWhiteSpace(MqttUserBox.Text))
            builder.WithCredentials(MqttUserBox.Text.Trim(), MqttPasswordBox.Password);

        return builder.Build();
    }

    private async Task<bool> ConnectMqttAsync(MqttClientOptions options, bool announceFailure = true)
    {
        EnsureMqttClient();
        var result = await _mqttClient!.ConnectAsync(options);
        _mqttConnected = result.ResultCode == MqttClientConnectResultCode.Success;
        if (_mqttConnected)
        {
            MqttStatusText.Text = $"已连接 · {MqttHostBox.Text.Trim()}:{MqttPortBox.Text.Trim()}";
            AddLog(MqttStatusText.Text, "OK");
        }
        else if (announceFailure)
        {
            MqttStatusText.Text = $"连接失败：{result.ResultCode}";
            AddLog(MqttStatusText.Text, "WARN");
        }
        return _mqttConnected;
    }

    private async Task TryMqttReconnectAsync()
    {
        if (_mqttReconnecting || _isClosing || _mqttConnectOptions is null) return;
        _mqttReconnecting = true;
        try
        {
            for (var attempt = 1; attempt <= 5 && _mqttDesiredConnected && !_isClosing; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (!_mqttDesiredConnected || _isClosing) return;
                MqttStatusText.Text = $"正在重连…（第 {attempt} 次）";
                try
                {
                    if (await ConnectMqttAsync(_mqttConnectOptions, false))
                    {
                        AddLog("MQTT 已自动重连。", "OK");
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AddLog($"MQTT 重连失败：{ex.Message}", "WARN");
                }
            }
            if (_mqttDesiredConnected)
            {
                _mqttDesiredConnected = false;
                MqttStatusText.Text = "重连失败，已停止自动重连";
            }
        }
        finally
        {
            _mqttReconnecting = false;
        }
    }

    private async void MqttConnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            EnsureMqttClient();
            _mqttDesiredConnected = false;
            if (_mqttClient!.IsConnected) await _mqttClient.DisconnectAsync();

            var options = BuildMqttOptions();
            _mqttConnectOptions = options;
            _mqttDesiredConnected = true;
            MqttStatusText.Text = "正在连接 Broker…";
            var connected = await ConnectMqttAsync(options);
            if (!connected) _mqttDesiredConnected = false;
        }
        catch (Exception ex)
        {
            _mqttConnected = false;
            _mqttDesiredConnected = false;
            MqttStatusText.Text = $"连接失败：{ex.Message}";
            AddError(MqttStatusText.Text);
        }
    }

    private async void MqttDisconnect_Click(object sender, RoutedEventArgs e)
    {
        _mqttDesiredConnected = false;
        try
        {
            if (_mqttClient?.IsConnected == true) await _mqttClient.DisconnectAsync();
        }
        catch (Exception ex)
        {
            AddLog($"MQTT 断开异常：{ex.Message}", "WARN");
        }
        _mqttConnected = false;
        MqttStatusText.Text = "未连接";
    }

    private async void MqttSubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        var topic = MqttSubscribeTopicBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(topic)) { MqttStatusText.Text = "请输入订阅主题"; return; }
        try
        {
            await _mqttClient.SubscribeAsync(new MqttTopicFilterBuilder()
                .WithTopic(topic)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build());
            MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已订阅 {topic}");
        }
        catch (Exception ex) { AddError($"订阅失败：{ex.Message}", false); }
    }

    private async void MqttUnsubscribe_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        var topic = MqttSubscribeTopicBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(topic)) { MqttStatusText.Text = "请输入主题"; return; }
        try
        {
            await _mqttClient.UnsubscribeAsync(topic);
            MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已取消订阅 {topic}");
        }
        catch (Exception ex) { AddError($"取消订阅失败：{ex.Message}", false); }
    }

    private async void MqttPublish_Click(object sender, RoutedEventArgs e)
    {
        if (_mqttClient?.IsConnected != true) { MqttStatusText.Text = "请先连接 Broker"; return; }
        var topic = MqttPublishTopicBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(topic)) { MqttStatusText.Text = "请输入发布主题"; return; }
        try
        {
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(topic)
                .WithPayload(MqttPayloadBox.Text)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtMostOnce)
                .Build();
            await _mqttClient.PublishAsync(message);
            MqttMessageList.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  已发布 {topic}");
        }
        catch (Exception ex) { AddError($"发布失败：{ex.Message}", false); }
    }

    private void LoadNetworkInterfaces()
    {
        NetworkInterfaceBox.Items.Clear();
        NetworkInterfaceBox.Items.Add("所有可用网卡");
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            NetworkInterfaceBox.Items.Add(nic.Name);
        NetworkInterfaceBox.SelectedIndex = 0;
    }

    private static string? GetLocalIpv4(NetworkInterface nic) =>
        nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();

    private async void SearchNetwork_Click(object sender, RoutedEventArgs e)
    {
        _networkScanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _networkScanCts = cts;

        NetworkDevices.Clear();
        NetworkStatusText.Text = "正在搜索局域网…";
        var selected = NetworkInterfaceBox.SelectedItem?.ToString();
        var adapters = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        (selected == "所有可用网卡" || n.Name == selected))
            .ToList();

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
        var found = new ConcurrentBag<NetworkDeviceRow>();
        var tasks = targets.Select(async ip =>
        {
            try
            {
                await gate.WaitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                if (cts.IsCancellationRequested) return;
                using var ping = new Ping();
                var reply = await ping.SendPingAsync(ip, 400);
                if (reply.Status == IPStatus.Success)
                    found.Add(await ProbeHostAsync(ip, cts.Token));
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                gate.Release();
            }
        }).ToList();

        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
        if (!ReferenceEquals(_networkScanCts, cts))
        {
            cts.Dispose();
            return;
        }
        if (cts.IsCancellationRequested) { NetworkStatusText.Text = "搜索已取消"; return; }

        foreach (var row in found.OrderBy(r => r.IpAddress, StringComparer.OrdinalIgnoreCase))
            NetworkDevices.Add(row);
        NetworkStatusText.Text = $"发现 {NetworkDevices.Count} 台可达设备";
        AddLog(NetworkStatusText.Text, "INFO");
    }

    private static async Task<NetworkDeviceRow> ProbeHostAsync(string ip, CancellationToken cancellationToken)
    {
        var probes = CommonServicePorts.Select(async p =>
        {
            var open = await IsPortOpenAsync(ip, p.Port, 300, cancellationToken);
            return (p.Port, p.Label, Open: open);
        }).ToArray();
        var results = await Task.WhenAll(probes);
        var match = results.FirstOrDefault(r => r.Open);
        return new NetworkDeviceRow
        {
            Name = ip == "127.0.0.1" ? "本机" : ip,
            IpAddress = ip,
            Port = match.Open ? match.Port.ToString(CultureInfo.InvariantCulture) : "—",
            Mode = match.Open ? match.Label : "IP 设备",
            Status = "在线",
            FoundAt = DateTime.Now.ToString("HH:mm:ss")
        };
    }

    private static async Task<bool> IsPortOpenAsync(string ip, int port, int timeoutMs, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);
            await client.ConnectAsync(IPAddress.Parse(ip), port, timeoutCts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async void QueryNetwork_Click(object sender, RoutedEventArgs e) =>
        await QueryNetworkAsync(NetworkIpBox.Text.Trim());

    private async Task QueryNetworkAsync(string ip)
    {
        if (!IPAddress.TryParse(ip, out var address))
        {
            NetworkStatusText.Text = "请输入有效 IP 地址";
            return;
        }
        NetworkStatusText.Text = "正在查询…";
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, Math.Clamp(ReadInt(NetworkTimeoutBox.Text, 2000), 100, 60000));
            if (reply.Status == IPStatus.Success)
            {
                var row = await ProbeHostAsync(ip, CancellationToken.None);
                var existing = NetworkDevices.FirstOrDefault(r => r.IpAddress == ip);
                if (existing is not null) NetworkDevices.Remove(existing);
                NetworkDevices.Insert(0, row);
                NetworkStatusText.Text = $"在线 · 往返 {reply.RoundtripTime} ms";
            }
            else
            {
                NetworkStatusText.Text = $"无响应 · {reply.Status}";
            }
        }
        catch (Exception ex)
        {
            NetworkStatusText.Text = $"查询失败：{ex.Message}";
        }
    }

    private async void RefreshNetwork_Click(object sender, RoutedEventArgs e)
    {
        if (NetworkGrid.SelectedItem is not NetworkDeviceRow row)
        {
            NetworkStatusText.Text = "请先选择设备";
            return;
        }
        NetworkIpBox.Text = row.IpAddress;
        await QueryNetworkAsync(row.IpAddress);
    }

    private async void ConnectCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (DeviceList.SelectedItem is not DeviceProfile device)
        {
            if (WorkspaceTabs.SelectedIndex == 8) SerialPageStatusText.Text = "请先在实时监视页选择设备";
            else TcpPageStatusText.Text = "请先在实时监视页选择设备";
            return;
        }

        if (WorkspaceTabs.SelectedIndex == 8)
        {
            device.Protocol = DeviceProtocol.ModbusRtu;
            device.SerialPort = string.IsNullOrWhiteSpace(SerialPagePortBox.Text) ? "COM1" : SerialPagePortBox.Text.Trim();
            var baudText = SerialPageBaudBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(baudText)) baudText = SerialPageBaudBox.SelectedItem?.ToString();
            device.BaudRate = Math.Clamp(ReadInt(baudText, device.BaudRate), 300, 921600);
            device.DataBits = SerialPageDataBitsBox.SelectedItem is int bits && bits is 7 or 8 ? bits : 8;
            device.Parity = SerialPageParityBox.SelectedItem is SerialParity parity ? parity : SerialParity.None;
            SerialPageStatusText.Text = $"正在连接 {device.SerialPort} …";
            await ConnectDeviceAsync(device);
            SerialPageStatusText.Text = device.IsConnected
                ? $"已连接 {device.SerialPort} · {device.BaudRate} · {device.DataBits}{device.Parity}"
                : "连接失败，请查看日志";
        }
        else
        {
            if (device.Protocol is DeviceProtocol.ModbusRtu or DeviceProtocol.Simulation)
                device.Protocol = DeviceProtocol.ModbusTcp;
            device.Host = string.IsNullOrWhiteSpace(TcpPageHostBox.Text) ? "127.0.0.1" : TcpPageHostBox.Text.Trim();
            device.Port = Math.Clamp(ReadInt(TcpPagePortBox.Text, 502), 1, 65535);
            TcpPageStatusText.Text = $"正在连接 {device.Host}:{device.Port} …";
            await ConnectDeviceAsync(device);
            TcpPageStatusText.Text = device.IsConnected
                ? $"已连接 {device.ProtocolLabel} · {device.Host}:{device.Port}"
                : "连接失败，请查看日志";
        }

        if (Devices.Contains(device))
        {
            DeviceList.SelectedItem = device;
            UpdateDeviceHeader(device);
            PopulateEditor(device);
            SaveConfig();
        }
    }

    private void AddSimulator_Click(object sender, RoutedEventArgs e)
    {
        var device = new DeviceProfile
        {
            Name = $"模拟设备 {Devices.Count(d => d.Protocol == DeviceProtocol.Simulation) + 1}",
            Protocol = DeviceProtocol.Simulation
        };
        device.Tags.Add(new TagPoint { Name = "模拟值", Address = "0", DataType = TagDataType.Float, FunctionCode = 3, Station = 1 });
        Devices.Add(device);
        if (SaveConfig()) AddLog($"已添加 {device.Name}。", "OK");
        UpdateCounters();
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

    private void AddError(string message, bool count = true)
    {
        if (count) _alertCount++;
        AddLog(message, "WARN");
        UpdateCounters();
    }

    private void UpdateCounters()
    {
        var online = Devices.Count(d => d.IsConnected);
        OnlineCountText.Text = online.ToString(CultureInfo.InvariantCulture);
        TagCountText.Text = Devices.SelectMany(d => d.Tags).Count(t => t.PollEnabled).ToString(CultureInfo.InvariantCulture);
        FrameCountText.Text = _frameCount.ToString(CultureInfo.InvariantCulture);
        AlertCountText.Text = _alertCount.ToString(CultureInfo.InvariantCulture);
        ConnectionStatusText.Text = $"●  {online} 台在线";
        PollStateText.Text = online > 0 ? "轮询运行中" : "轮询已暂停";
        if (online > 0)
        {
            _isPolling = true;
            if (!_pollTimer.IsEnabled) _pollTimer.Start();
        }
        else
        {
            _isPolling = false;
            _pollTimer.Stop();
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isClosing && _mqttClient?.IsConnected == true)
        {
            e.Cancel = true;
            _isClosing = true;
            _mqttDesiredConnected = false;
            try { await _mqttClient.DisconnectAsync(); } catch { }
            Close();
            return;
        }

        _isClosing = true;
        _pollTimer.Stop();
        _networkScanCts?.Cancel();
        _networkScanCts?.Dispose();
        _networkScanCts = null;

        _settings.AutoOpenWorkspace = StartupCheckBox.IsChecked == true;
        _settings.EnableHotkeys = HotkeyCheckBox.IsChecked == true;
        _settings.LastWorkspaceIndex = WorkspaceTabs.SelectedIndex;
        _settings.DarkTheme = _darkTheme;
        try { _settingsStore.Save(_settings); } catch { }
        SaveConfig();
        _sessions.Dispose();
        _plcPageSession?.Dispose();
        _plcPageSession = null;
        _mqttClient?.Dispose();
        _mqttClient = null;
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

public sealed record ProtocolOption(DeviceProtocol Value, string Label)
{
    public override string ToString() => Label;
}

public sealed record SiemensSeriesOption(SiemensSeries Value, string Label)
{
    public override string ToString() => Label;
}
