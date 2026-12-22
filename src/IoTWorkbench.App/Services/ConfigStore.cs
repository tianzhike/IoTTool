using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using IoTWorkbench.Models;

namespace IoTWorkbench.Services;

public sealed class ConfigStore
{
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, "devices.json");
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public ObservableCollection<DeviceProfile> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var devices = JsonSerializer.Deserialize<ObservableCollection<DeviceProfile>>(File.ReadAllText(_path), _options);
                if (devices is { Count: > 0 })
                {
                    foreach (var device in devices)
                    {
                        device.IsConnected = false;
                        foreach (var tag in device.Tags) tag.Quality = "未连接";
                    }
                    return devices;
                }
            }
        }
        catch { }
        return CreateDefaults();
    }

    public void Save(IEnumerable<DeviceProfile> devices)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(_path, JsonSerializer.Serialize(devices, _options));
    }

    private static ObservableCollection<DeviceProfile> CreateDefaults()
    {
        var demo = new DeviceProfile
        {
            Name = "演示设备 · Modbus TCP",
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
