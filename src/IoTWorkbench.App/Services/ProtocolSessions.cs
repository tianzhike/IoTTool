using System.Globalization;
using System.Text;
using IoTClient;
using IoTClient.Clients.Modbus;
using IoTClient.Clients.PLC;
using IoTClient.Common.Enums;
using IoTClient.Enums;
using IoTClient.Interfaces;
using IoTWorkbench.Models;

namespace IoTWorkbench.Services;

public sealed record SessionResult(bool IsSuccess, object? Value = null, string? Error = null,
    string? Request = null, string? Response = null, double? ElapsedMs = null);

public interface IProtocolSession : IDisposable
{
    bool Connected { get; }
    Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default);
    Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default);
    Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default);
    Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default);
    Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default);
}

internal static class SessionRunner
{
    public static Task<SessionResult> RunAsync(Func<SessionResult> work, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return work();
            }
            catch (OperationCanceledException)
            {
                return new SessionResult(false, Error: "操作已取消");
            }
            catch (Exception ex)
            {
                return new SessionResult(false, Error: ex.Message);
            }
        });
    }
}

public static class ProtocolSessionFactory
{
    public static IProtocolSession Create(DeviceProfile profile)
    {
        return profile.Protocol switch
        {
            DeviceProtocol.Simulation => new SimulationSession(profile),
            DeviceProtocol.ModbusTcp => new ModbusSession(new ModbusTcpClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.ModbusRtu => new ModbusSession(new ModbusRtuClient(profile.SerialPort, profile.BaudRate,
                Math.Clamp(profile.DataBits, 7, 8), System.IO.Ports.StopBits.One, ToPortParity(profile.Parity), profile.Timeout)),
            DeviceProtocol.ModbusRtuOverTcp => new ModbusSession(new ModbusRtuOverTcpClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.SiemensS7 => new PlcSession(new SiemensClient(ToSiemensVersion(profile.SiemensSeries), profile.Host, profile.Port,
                profile.Slot, profile.Rack, profile.Timeout)),
            DeviceProtocol.MitsubishiMc => new PlcSession(new MitsubishiClient(MitsubishiVersion.Qna_3E, profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.OmronFins => new PlcSession(new OmronFinsClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.AllenBradley => new PlcSession(new AllenBradleyClient(profile.Host, profile.Port, profile.Slot, profile.Timeout)),
            _ => throw new ArgumentOutOfRangeException(nameof(profile.Protocol))
        };
    }

    private static System.IO.Ports.Parity ToPortParity(SerialParity parity) => parity switch
    {
        SerialParity.Even => System.IO.Ports.Parity.Even,
        SerialParity.Odd => System.IO.Ports.Parity.Odd,
        _ => System.IO.Ports.Parity.None
    };

    private static SiemensVersion ToSiemensVersion(SiemensSeries series) => series switch
    {
        SiemensSeries.S7_200 => SiemensVersion.S7_200,
        SiemensSeries.S7_200Smart => SiemensVersion.S7_200Smart,
        SiemensSeries.S7_300 => SiemensVersion.S7_300,
        SiemensSeries.S7_400 => SiemensVersion.S7_400,
        SiemensSeries.S7_1500 => SiemensVersion.S7_1500,
        _ => SiemensVersion.S7_1200
    };
}

internal sealed class PlcSession : IProtocolSession
{
    private readonly IIoTClient _client;
    public PlcSession(IIoTClient client) => _client = client;
    public bool Connected => _client.Connected;

    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => FromResult(_client.Open()), cancellationToken);

    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => FromResult(_client.Close()), cancellationToken);

    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() =>
        {
            return tag.DataType switch
            {
                TagDataType.Bool => ToSession(_client.ReadBoolean(tag.Address)),
                TagDataType.Int16 => ToSession(_client.ReadInt16(tag.Address)),
                TagDataType.UInt16 => ToSession(_client.ReadUInt16(tag.Address)),
                TagDataType.Int32 => ToSession(_client.ReadInt32(tag.Address)),
                TagDataType.UInt32 => ToSession(_client.ReadUInt32(tag.Address)),
                TagDataType.Float => ToSession(_client.ReadFloat(tag.Address)),
                TagDataType.Double => ToSession(_client.ReadDouble(tag.Address)),
                TagDataType.String => ToSession(_client.ReadString(tag.Address)),
                _ => new SessionResult(false, Error: "不支持的数据类型")
            };
        }, cancellationToken);

    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() =>
        {
            Result result = tag.DataType switch
            {
                TagDataType.Bool => _client.Write(tag.Address, bool.Parse(value.Trim())),
                TagDataType.Int16 => _client.Write(tag.Address, short.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.UInt16 => _client.Write(tag.Address, ushort.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.Int32 => _client.Write(tag.Address, int.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.UInt32 => _client.Write(tag.Address, uint.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.Float => _client.Write(tag.Address, float.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.Double => _client.Write(tag.Address, double.Parse(value.Trim(), CultureInfo.InvariantCulture)),
                TagDataType.String => _client.Write(tag.Address, value),
                _ => new Result { IsSucceed = false, Err = "不支持的数据类型" }
            };
            return FromResult(result);
        }, cancellationToken);

    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => ToSession(_client.SendPackageSingle(payload)), cancellationToken);

    public void Dispose()
    {
        try { _client.Close(); } catch { }
        try { if (_client is IDisposable disposable) disposable.Dispose(); } catch { }
    }

    private static SessionResult FromResult(Result result) => new(result.IsSucceed, Error: result.IsSucceed ? null : result.Err,
        Request: result.Requst, Response: result.Response, ElapsedMs: result.TimeConsuming);

    private static SessionResult ToSession<T>(Result<T> result) => new(result.IsSucceed, result.Value,
        result.IsSucceed ? null : result.Err, result.Requst, result.Response, result.TimeConsuming);
}

internal sealed class ModbusSession : IProtocolSession
{
    private readonly IModbusClient _client;
    public ModbusSession(IModbusClient client) => _client = client;
    public bool Connected => _client.Connected;

    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => FromResult(_client.Open()), cancellationToken);

    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => FromResult(_client.Close()), cancellationToken);

    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() =>
        {
            var station = tag.Station;
            var function = tag.FunctionCode;
            return tag.DataType switch
            {
                TagDataType.Bool => ToSession(function == 2
                    ? _client.ReadDiscrete(tag.Address, station, (byte)2)
                    : _client.ReadCoil(tag.Address, station, (byte)1)),
                TagDataType.Int16 => ToSession(_client.ReadInt16(tag.Address, station, function)),
                TagDataType.UInt16 => ToSession(_client.ReadUInt16(tag.Address, station, function)),
                TagDataType.Int32 => ToSession(_client.ReadInt32(tag.Address, station, function)),
                TagDataType.UInt32 => ToSession(_client.ReadUInt32(tag.Address, station, function)),
                TagDataType.Float => ToSession(_client.ReadFloat(tag.Address, station, function)),
                TagDataType.Double => ToSession(_client.ReadDouble(tag.Address, station, function)),
                TagDataType.String => ReadString(tag),
                _ => new SessionResult(false, Error: "不支持的数据类型")
            };
        }, cancellationToken);

    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() =>
        {
            var station = tag.Station;
            var function = tag.FunctionCode == 5 || tag.FunctionCode == 15 || tag.FunctionCode == 16 ? tag.FunctionCode : (byte)16;
            var text = value.Trim();
            Result result = tag.DataType switch
            {
                TagDataType.Bool => _client.Write(tag.Address, bool.Parse(text), station, (byte)5),
                TagDataType.Int16 => _client.Write(tag.Address, short.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.UInt16 => _client.Write(tag.Address, ushort.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.Int32 => _client.Write(tag.Address, int.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.UInt32 => _client.Write(tag.Address, uint.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.Float => _client.Write(tag.Address, float.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.Double => _client.Write(tag.Address, double.Parse(text, CultureInfo.InvariantCulture), station, function),
                TagDataType.String => _client.Write(tag.Address, Encoding.ASCII.GetBytes(value), station, (byte)16, false),
                _ => new Result { IsSucceed = false, Err = "不支持的数据类型" }
            };
            return FromResult(result);
        }, cancellationToken);

    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default) =>
        SessionRunner.RunAsync(() => ToSession(_client.SendPackageReliable(payload)), cancellationToken);

    public void Dispose()
    {
        try { _client.Close(); } catch { }
        try { if (_client is IDisposable disposable) disposable.Dispose(); } catch { }
    }

    private SessionResult ReadString(TagPoint tag)
    {
        var result = _client.Read(tag.Address, tag.Station, tag.FunctionCode, (ushort)Math.Max(tag.Length, 1), true);
        if (!result.IsSucceed) return ToSession(result);
        var bytes = result.Value ?? Array.Empty<byte>();
        return new SessionResult(true, Encoding.ASCII.GetString(bytes).TrimEnd('\0'), result.Err,
            result.Requst, result.Response, result.TimeConsuming);
    }

    private static SessionResult FromResult(Result result) => new(result.IsSucceed, Error: result.IsSucceed ? null : result.Err,
        Request: result.Requst, Response: result.Response, ElapsedMs: result.TimeConsuming);

    private static SessionResult ToSession<T>(Result<T> result) => new(result.IsSucceed, result.Value,
        result.IsSucceed ? null : result.Err, result.Requst, result.Response, result.TimeConsuming);
}

internal sealed class SimulationSession : IProtocolSession
{
    private readonly object _gate = new();
    private readonly Dictionary<string, object> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random _random = new();
    private bool _connected;

    public SimulationSession(DeviceProfile profile) { }
    public bool Connected => _connected;

    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) _connected = true;
        return Task.FromResult(new SessionResult(true));
    }

    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) _connected = false;
        return Task.FromResult(new SessionResult(true));
    }

    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(new SessionResult(false, Error: "操作已取消"));

        lock (_gate)
        {
            if (!_connected) return Task.FromResult(new SessionResult(false, Error: "模拟设备未连接"));

            if (!_values.TryGetValue(tag.Id, out var existing) || !ValueMatches(existing, tag.DataType))
            {
                existing = CreateInitial(tag.DataType, tag.Length);
                _values[tag.Id] = existing;
            }

            object value;
            switch (tag.DataType)
            {
                case TagDataType.Bool:
                    value = existing is bool b && b;
                    break;
                case TagDataType.String:
                    value = FitString(existing as string ?? string.Empty, tag.Length);
                    break;
                default:
                    var current = existing is double d ? d : Convert.ToDouble(existing, CultureInfo.InvariantCulture);
                    var next = current + Math.Sin(DateTime.Now.Ticks / 10_000_000d) * .15 + (_random.NextDouble() - .5) * .08;
                    _values[tag.Id] = next;
                    value = ConvertNumber(tag.DataType, next);
                    break;
            }

            return Task.FromResult(new SessionResult(true, value, ElapsedMs: 1.2));
        }
    }

    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(new SessionResult(false, Error: "操作已取消"));

        lock (_gate)
        {
            if (!_connected) return Task.FromResult(new SessionResult(false, Error: "模拟设备未连接"));
            if (!TryParseTyped(tag.DataType, tag.Length, value, out var parsed))
                return Task.FromResult(new SessionResult(false, Error: $"写入值“{value}”与类型 {tag.DataType} 不匹配"));
            _values[tag.Id] = parsed;
            return Task.FromResult(new SessionResult(true, parsed, ElapsedMs: .8));
        }
    }

    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromResult(new SessionResult(false, Error: "操作已取消"));
        if (!_connected) return Task.FromResult(new SessionResult(false, Error: "模拟设备未连接"));
        return Task.FromResult(new SessionResult(true, payload, Request: Convert.ToHexString(payload), Response: "53 49 4D 2D 4F 4B", ElapsedMs: .5));
    }

    public void Dispose()
    {
        lock (_gate) _connected = false;
    }

    private object CreateInitial(TagDataType type, int length)
    {
        if (type == TagDataType.Bool) return _random.Next(2) == 0;
        if (type == TagDataType.String)
        {
            var seed = $"SIM-{20 + _random.NextDouble() * 10:0.00}";
            return FitString(seed, length);
        }
        return 20 + _random.NextDouble() * 10;
    }

    private static bool ValueMatches(object value, TagDataType type) => type switch
    {
        TagDataType.Bool => value is bool,
        TagDataType.String => value is string,
        _ => value is double or float or short or ushort or int or uint or long
    };

    private static object ConvertNumber(TagDataType type, double value) => type switch
    {
        TagDataType.Int16 => (object)(short)Math.Clamp(Math.Round(value), short.MinValue, short.MaxValue),
        TagDataType.UInt16 => (object)(ushort)Math.Clamp(Math.Round(value), ushort.MinValue, ushort.MaxValue),
        TagDataType.Int32 => (object)(int)Math.Clamp(Math.Round(value * 10), int.MinValue, int.MaxValue),
        TagDataType.UInt32 => (object)(uint)Math.Clamp(Math.Round(value * 10), (double)uint.MinValue, (double)uint.MaxValue),
        TagDataType.Float => (object)(float)value,
        TagDataType.Double => value,
        _ => value
    };

    private static bool TryParseTyped(TagDataType type, int length, string text, out object parsed)
    {
        var s = text.Trim();
        switch (type)
        {
            case TagDataType.Bool:
                if (s == "1") { parsed = true; return true; }
                if (s == "0") { parsed = false; return true; }
                if (bool.TryParse(s, out var b)) { parsed = b; return true; }
                parsed = false;
                return false;
            case TagDataType.String:
                parsed = FitString(text, length);
                return true;
            case TagDataType.Int16:
                if (short.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i16)) { parsed = (double)i16; return true; }
                parsed = 0d; return false;
            case TagDataType.UInt16:
                if (ushort.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u16)) { parsed = (double)u16; return true; }
                parsed = 0d; return false;
            case TagDataType.Int32:
                if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i32)) { parsed = (double)i32; return true; }
                parsed = 0d; return false;
            case TagDataType.UInt32:
                if (uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u32)) { parsed = (double)u32; return true; }
                parsed = 0d; return false;
            case TagDataType.Float:
                if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) { parsed = (double)f; return true; }
                parsed = 0d; return false;
            case TagDataType.Double:
                if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) { parsed = d; return true; }
                parsed = 0d; return false;
            default:
                parsed = 0d;
                return false;
        }
    }

    private static string FitString(string value, int length)
    {
        if (length <= 0 || value.Length <= length) return value;
        return value[..length];
    }
}
