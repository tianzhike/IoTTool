using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using IoTWorkbench.Models;

namespace IoTWorkbench.Services;

public sealed class ConfigStore
{
    private readonly string _path;
    private readonly string _legacyPath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string? LastError { get; private set; }
    public string ConfigPath => _path;

    public ConfigStore(string? directory = null)
    {
        var baseDirectory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IoTWorkbench");
        _path = Path.Combine(baseDirectory, "devices.json");
        _legacyPath = Path.Combine(AppContext.BaseDirectory, "devices.json");
    }

    public ObservableCollection<DeviceProfile> Load()
    {
        LastError = null;

        if (TryLoadFile(_path, out var devices))
            return Normalize(devices);

        if (!File.Exists(_path) && File.Exists(_legacyPath) && TryLoadFile(_legacyPath, out var legacy))
        {
            var normalized = Normalize(legacy);
            try { Save(normalized); } catch { /* 迁移失败不阻塞启动 */ }
            return normalized;
        }

        if (File.Exists(_path) && LastError is not null)
            BackupCorruptFile(_path);

        return CreateDefaults();
    }

    public void Save(IEnumerable<DeviceProfile> devices)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(devices, _options);
        var tempPath = _path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _path, overwrite: true);
            LastError = null;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }

    private bool TryLoadFile(string path, out ObservableCollection<DeviceProfile> devices)
    {
        devices = new ObservableCollection<DeviceProfile>();
        if (!File.Exists(path)) return false;

        try
        {
            var json = File.ReadAllText(path);
            var parsed = JsonSerializer.Deserialize<ObservableCollection<DeviceProfile>>(json, _options);
            if (parsed is null)
            {
                LastError = $"配置文件 {path} 内容为空或格式无效，已加载内置演示设备。";
                return false;
            }
            devices = parsed;
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"读取配置文件 {path} 失败：{ex.Message}。已备份损坏文件并加载演示设备。";
            return false;
        }
    }

    private static ObservableCollection<DeviceProfile> Normalize(ObservableCollection<DeviceProfile> devices)
    {
        foreach (var device in devices)
        {
            if (string.IsNullOrWhiteSpace(device.Id)) device.Id = Guid.NewGuid().ToString("N");
            if (device.Tags is null) device.Tags = new ObservableCollection<TagPoint>();
            if (string.IsNullOrWhiteSpace(device.Name)) device.Name = "未命名设备";
            if (string.IsNullOrWhiteSpace(device.Host)) device.Host = "127.0.0.1";
            if (string.IsNullOrWhiteSpace(device.SerialPort)) device.SerialPort = "COM1";
            device.Port = Math.Clamp(device.Port, 1, 65535);
            device.Timeout = Math.Clamp(device.Timeout, 100, 60000);
            device.BaudRate = Math.Clamp(device.BaudRate, 300, 921600);
            device.DataBits = device.DataBits is 7 or 8 ? device.DataBits : 8;
            if (!Enum.IsDefined(device.Parity)) device.Parity = SerialParity.None;
            if (!Enum.IsDefined(device.SiemensSeries)) device.SiemensSeries = SiemensSeries.S7_1200;
            device.Station = (byte)Math.Clamp((int)device.Station, 1, 247);
            device.Rack = (byte)Math.Clamp((int)device.Rack, 0, 7);
            device.Slot = (byte)Math.Clamp((int)device.Slot, 0, 31);
            device.IsConnected = false;
            foreach (var tag in device.Tags)
            {
                if (string.IsNullOrWhiteSpace(tag.Id)) tag.Id = Guid.NewGuid().ToString("N");
                tag.Value = "—";
                tag.Quality = "未连接";
                tag.LastUpdated = null;
                if (tag.Length < 1) tag.Length = 1;
                tag.Station = (byte)Math.Clamp((int)tag.Station, 1, 247);
            }
        }
        return devices;
    }

    private static void BackupCorruptFile(string path)
    {
        try
        {
            var backup = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(path, backup, overwrite: true);
        }
        catch { }
    }

    private static ObservableCollection<DeviceProfile> CreateDefaults()
    {
        var demo = new DeviceProfile
        {
            Name = "演示设备 · 模拟",
            Protocol = DeviceProtocol.Simulation,
            Host = "127.0.0.1",
            Port = 502,
            Station = 1
        };
        demo.Tags.Add(new TagPoint { Name = "炉温", Address = "0", DataType = TagDataType.Float, FunctionCode = 3, Station = 1, WriteValue = "25.0" });
        demo.Tags.Add(new TagPoint { Name = "压力", Address = "1", DataType = TagDataType.Float, FunctionCode = 3, Station = 1, WriteValue = "1.2" });
        demo.Tags.Add(new TagPoint { Name = "运行状态", Address = "0", DataType = TagDataType.Bool, FunctionCode = 1, Station = 1, WriteValue = "true" });
        demo.Tags.Add(new TagPoint { Name = "批次号", Address = "10", DataType = TagDataType.String, FunctionCode = 3, Station = 1, Length = 8, WriteValue = "SIM-001" });
        return new ObservableCollection<DeviceProfile> { demo };
    }
}
