using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace IoTWorkbench.Models;

public enum DeviceProtocol
{
    Simulation,
    ModbusTcp,
    ModbusRtu,
    ModbusRtuOverTcp,
    SiemensS7,
    MitsubishiMc,
    OmronFins,
    AllenBradley
}

public enum TagDataType
{
    Bool,
    Int16,
    UInt16,
    Int32,
    UInt32,
    Float,
    Double,
    String
}

public enum SerialParity
{
    None,
    Even,
    Odd
}

public enum SiemensSeries
{
    S7_200,
    S7_200Smart,
    S7_300,
    S7_400,
    S7_1200,
    S7_1500
}

public sealed class DeviceProfile : INotifyPropertyChanged
{
    private string _name = "新设备";
    private DeviceProtocol _protocol = DeviceProtocol.ModbusTcp;
    private string _host = "127.0.0.1";
    private int _port = 502;
    private string _serialPort = "COM1";
    private int _baudRate = 9600;
    private int _dataBits = 8;
    private SerialParity _parity = SerialParity.None;
    private SiemensSeries _siemensSeries = SiemensSeries.S7_1200;
    private byte _station = 1;
    private int _timeout = 1500;
    private byte _rack;
    private byte _slot;
    private bool _isConnected;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ObservableCollection<TagPoint> Tags { get; set; } = new();

    public string Name { get => _name; set => Set(ref _name, value); }
    public DeviceProtocol Protocol { get => _protocol; set => Set(ref _protocol, value); }
    public string Host { get => _host; set => Set(ref _host, value); }
    public int Port { get => _port; set => Set(ref _port, value); }
    public string SerialPort { get => _serialPort; set => Set(ref _serialPort, value); }
    public int BaudRate { get => _baudRate; set => Set(ref _baudRate, value); }
    public int DataBits { get => _dataBits; set => Set(ref _dataBits, value); }
    public SerialParity Parity { get => _parity; set => Set(ref _parity, value); }
    public SiemensSeries SiemensSeries { get => _siemensSeries; set => Set(ref _siemensSeries, value); }
    public byte Station { get => _station; set => Set(ref _station, value); }
    public int Timeout { get => _timeout; set => Set(ref _timeout, value); }
    public byte Rack { get => _rack; set => Set(ref _rack, value); }
    public byte Slot { get => _slot; set => Set(ref _slot, value); }

    [JsonIgnore]
    public bool IsConnected { get => _isConnected; set => Set(ref _isConnected, value); }

    public string ProtocolLabel => GetProtocolLabel(Protocol);

    public static string GetProtocolLabel(DeviceProtocol protocol) => protocol switch
    {
        DeviceProtocol.Simulation => "模拟设备",
        DeviceProtocol.ModbusTcp => "Modbus TCP",
        DeviceProtocol.ModbusRtu => "Modbus RTU",
        DeviceProtocol.ModbusRtuOverTcp => "Modbus RTU over TCP",
        DeviceProtocol.SiemensS7 => "西门子 S7",
        DeviceProtocol.MitsubishiMc => "三菱 MC",
        DeviceProtocol.OmronFins => "欧姆龙 FINS",
        DeviceProtocol.AllenBradley => "Allen-Bradley",
        _ => protocol.ToString()
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(Protocol)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ProtocolLabel)));
    }
}

public sealed class TagPoint : INotifyPropertyChanged
{
    private string _name = "新点位";
    private string _address = "0";
    private TagDataType _dataType = TagDataType.UInt16;
    private byte _functionCode = 3;
    private byte _station = 1;
    private int _length = 1;
    private bool _pollEnabled = true;
    private string _value = "—";
    private string _quality = "未连接";
    private string _writeValue = "";
    private DateTime? _lastUpdated;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Address { get => _address; set => Set(ref _address, value); }
    public TagDataType DataType { get => _dataType; set => Set(ref _dataType, value); }
    public byte FunctionCode { get => _functionCode; set => Set(ref _functionCode, value); }
    public byte Station { get => _station; set => Set(ref _station, value); }
    public int Length { get => _length; set => Set(ref _length, Math.Max(1, value)); }
    public bool PollEnabled { get => _pollEnabled; set => Set(ref _pollEnabled, value); }

    [JsonIgnore]
    public string Value { get => _value; set => Set(ref _value, value); }
    [JsonIgnore]
    public string Quality { get => _quality; set => Set(ref _quality, value); }
    public string WriteValue { get => _writeValue; set => Set(ref _writeValue, value); }
    [JsonIgnore]
    public DateTime? LastUpdated { get => _lastUpdated; set => Set(ref _lastUpdated, value); }
    [JsonIgnore]
    public string UpdatedText => LastUpdated?.ToString("HH:mm:ss.fff") ?? "—";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name == nameof(LastUpdated)) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdatedText)));
    }
}
