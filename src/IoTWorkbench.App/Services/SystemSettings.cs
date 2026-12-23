using System.IO;
using System.Text.Json;

namespace IoTWorkbench.Services;

public sealed class SystemSettings
{
    public bool AutoOpenWorkspace { get; set; }
    public bool EnableHotkeys { get; set; } = true;
    public bool DarkTheme { get; set; }
    public int LastWorkspaceIndex { get; set; }
}

public sealed class SystemSettingsStore
{
    private readonly string _path;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public string? LastError { get; private set; }

    public SystemSettingsStore(string? directory = null)
    {
        var baseDirectory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IoTWorkbench");
        _path = Path.Combine(baseDirectory, "system-settings.json");
    }

    public SystemSettings Load()
    {
        LastError = null;
        try
        {
            if (!File.Exists(_path)) return new SystemSettings();
            var parsed = JsonSerializer.Deserialize<SystemSettings>(File.ReadAllText(_path), _options);
            return parsed ?? new SystemSettings();
        }
        catch (Exception ex)
        {
            LastError = $"读取系统设置失败：{ex.Message}，已使用默认设置。";
            return new SystemSettings();
        }
    }

    public void Save(SystemSettings settings)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
        var tempPath = _path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, JsonSerializer.Serialize(settings, _options));
            File.Move(tempPath, _path, overwrite: true);
            LastError = null;
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        }
    }
}
