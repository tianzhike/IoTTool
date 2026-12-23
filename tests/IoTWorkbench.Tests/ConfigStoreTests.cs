using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using IoTWorkbench.Models;
using IoTWorkbench.Services;
using Xunit;

namespace IoTWorkbench.Tests;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "IoTWorkbenchTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true); } catch { }
    }

    [Fact]
    public void SaveAndLoad_RoundTripsConfig_AndDropsRuntimeState()
    {
        var store = new ConfigStore(_directory);
        var device = new DeviceProfile
        {
            Name = "测试设备",
            Protocol = DeviceProtocol.ModbusTcp,
            Host = "10.0.0.5",
            Port = 502,
            DataBits = 7,
            Parity = SerialParity.Even,
            IsConnected = true
        };
        var tag = new TagPoint
        {
            Name = "温度",
            Address = "100",
            DataType = TagDataType.Float,
            FunctionCode = 4,
            Station = 2,
            Length = 3,
            PollEnabled = false,
            WriteValue = "12.5",
            Value = "99.9",
            Quality = "Good",
            LastUpdated = DateTime.Now
        };
        device.Tags.Add(tag);

        store.Save(new[] { device });
        var raw = File.ReadAllText(store.ConfigPath);
        Assert.DoesNotContain("\"IsConnected\"", raw);
        Assert.DoesNotContain("\"Value\"", raw);
        Assert.DoesNotContain("\"Quality\"", raw);
        Assert.DoesNotContain("\"LastUpdated\"", raw);
        Assert.DoesNotContain(".tmp", string.Join("|", Directory.GetFiles(_directory)));

        var loaded = new ConfigStore(_directory).Load();
        var loadedDevice = Assert.Single(loaded);
        Assert.Equal("测试设备", loadedDevice.Name);
        Assert.Equal(7, loadedDevice.DataBits);
        Assert.Equal(SerialParity.Even, loadedDevice.Parity);
        Assert.False(loadedDevice.IsConnected);

        var loadedTag = Assert.Single(loadedDevice.Tags);
        Assert.Equal("温度", loadedTag.Name);
        Assert.Equal(100.ToString(), loadedTag.Address);
        Assert.Equal(TagDataType.Float, loadedTag.DataType);
        Assert.Equal((byte)4, loadedTag.FunctionCode);
        Assert.Equal((byte)2, loadedTag.Station);
        Assert.Equal(3, loadedTag.Length);
        Assert.False(loadedTag.PollEnabled);
        Assert.Equal("—", loadedTag.Value);
        Assert.Equal("未连接", loadedTag.Quality);
        Assert.Null(loadedTag.LastUpdated);
    }

    [Fact]
    public void EmptySavedList_LoadsAsEmpty_NotDefaults()
    {
        var store = new ConfigStore(_directory);
        store.Save(Array.Empty<DeviceProfile>());
        var loaded = new ConfigStore(_directory).Load();
        Assert.Empty(loaded);
        Assert.Null(store.LastError);
    }

    [Fact]
    public void CorruptFile_LoadsDefaults_ReportsError_AndBacksUpFile()
    {
        Directory.CreateDirectory(_directory);
        var store = new ConfigStore(_directory);
        File.WriteAllText(store.ConfigPath, "{ not valid json");

        var loaded = store.Load();

        Assert.Single(loaded);
        Assert.Equal(DeviceProtocol.Simulation, loaded[0].Protocol);
        Assert.NotNull(store.LastError);
        Assert.Contains(Directory.GetFiles(_directory), f => f.Contains(".corrupt-") && f.EndsWith(".bak"));
    }

    [Fact]
    public void MissingFile_LoadsDefaults_WithoutError()
    {
        var store = new ConfigStore(_directory);
        var loaded = store.Load();
        Assert.Single(loaded);
        Assert.Null(store.LastError);
    }
}
