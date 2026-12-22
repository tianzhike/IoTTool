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

public static class ProtocolSessionFactory
{
    public static IProtocolSession Create(DeviceProfile profile)
    {
        return profile.Protocol switch
        {
            DeviceProtocol.Simulation => new SimulationSession(profile),
            DeviceProtocol.ModbusTcp => new ModbusSession(new ModbusTcpClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.ModbusRtu => new ModbusSession(new ModbusRtuClient(profile.SerialPort, profile.BaudRate, 8,
                System.IO.Ports.StopBits.One, System.IO.Ports.Parity.None, profile.Timeout)),
            DeviceProtocol.ModbusRtuOverTcp => new ModbusSession(new ModbusRtuOverTcpClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.SiemensS7 => new PlcSession(new SiemensClient(SiemensVersion.S7_1200, profile.Host, profile.Port,
                profile.Slot, profile.Rack, profile.Timeout)),
            DeviceProtocol.MitsubishiMc => new PlcSession(new MitsubishiClient(MitsubishiVersion.Qna_3E, profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.OmronFins => new PlcSession(new OmronFinsClient(profile.Host, profile.Port, profile.Timeout)),
            DeviceProtocol.AllenBradley => new PlcSession(new AllenBradleyClient(profile.Host, profile.Port, profile.Slot, profile.Timeout)),
            _ => throw new ArgumentOutOfRangeException()
        };
    }
}

internal sealed class PlcSession : IProtocolSession
{
    private readonly IIoTClient _client;
    public PlcSession(IIoTClient client) => _client = client;
    public bool Connected => _client.Connected;
    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default) => Task.Run(() => FromResult(_client.Open()), cancellationToken);
    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default) => Task.Run(() => FromResult(_client.Close()), cancellationToken);

    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var result = tag.DataType switch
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
        return result;
    }, cancellationToken);

    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            var result = tag.DataType switch
            {
                TagDataType.Bool => _client.Write(tag.Address, bool.Parse(value)),
                TagDataType.Int16 => _client.Write(tag.Address, short.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.UInt16 => _client.Write(tag.Address, ushort.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.Int32 => _client.Write(tag.Address, int.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.UInt32 => _client.Write(tag.Address, uint.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.Float => _client.Write(tag.Address, float.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.Double => _client.Write(tag.Address, double.Parse(value, CultureInfo.InvariantCulture)),
                TagDataType.String => _client.Write(tag.Address, value),
                _ => new Result { IsSucceed = false, Err = "不支持的数据类型" }
            };
            return FromResult(result);
        }
        catch (Exception ex) { return new SessionResult(false, Error: ex.Message); }
    }, cancellationToken);

    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default) => Task.Run(() =>
        ToSession(_client.SendPackageSingle(payload)), cancellationToken);
    public void Dispose() => _client.Close();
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
    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default) => Task.Run(() => FromResult(_client.Open()), cancellationToken);
    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default) => Task.Run(() => FromResult(_client.Close()), cancellationToken);

    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            var station = tag.Station;
            var function = tag.FunctionCode;
            return tag.DataType switch
            {
                TagDataType.Bool => ToSession(function == 2 ? _client.ReadDiscrete(tag.Address, station, function) : _client.ReadCoil(tag.Address, station, function)),
                TagDataType.Int16 => ToSession(_client.ReadInt16(tag.Address, station, function)),
                TagDataType.UInt16 => ToSession(_client.ReadUInt16(tag.Address, station, function)),
                TagDataType.Int32 => ToSession(_client.ReadInt32(tag.Address, station, function)),
                TagDataType.UInt32 => ToSession(_client.ReadUInt32(tag.Address, station, function)),
                TagDataType.Float => ToSession(_client.ReadFloat(tag.Address, station, function)),
                TagDataType.Double => ToSession(_client.ReadDouble(tag.Address, station, function)),
                TagDataType.String => ReadString(tag),
                _ => new SessionResult(false, Error: "不支持的数据类型")
            };
        }
        catch (Exception ex) { return new SessionResult(false, Error: ex.Message); }
    }, cancellationToken);

    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        try
        {
            var station = tag.Station;
            var function = tag.FunctionCode == 5 || tag.FunctionCode == 15 || tag.FunctionCode == 16 ? tag.FunctionCode : (byte)16;
            var result = tag.DataType switch
            {
                TagDataType.Bool => _client.Write(tag.Address, bool.Parse(value), station, (byte)5),
                TagDataType.Int16 => _client.Write(tag.Address, short.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.UInt16 => _client.Write(tag.Address, ushort.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.Int32 => _client.Write(tag.Address, int.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.UInt32 => _client.Write(tag.Address, uint.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.Float => _client.Write(tag.Address, float.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.Double => _client.Write(tag.Address, double.Parse(value, CultureInfo.InvariantCulture), station, function),
                TagDataType.String => _client.Write(tag.Address, Encoding.ASCII.GetBytes(value), station, function, false),
                _ => new Result { IsSucceed = false, Err = "不支持的数据类型" }
            };
            return FromResult(result);
        }
        catch (Exception ex) { return new SessionResult(false, Error: ex.Message); }
    }, cancellationToken);

    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default) => Task.Run(() =>
        ToSession(_client.SendPackageReliable(payload)), cancellationToken);
    public void Dispose() => _client.Close();

    private SessionResult ReadString(TagPoint tag)
    {
        var result = _client.Read(tag.Address, tag.Station, tag.FunctionCode, (ushort)Math.Max(tag.Length, 1), true);
        if (!result.IsSucceed) return ToSession(result);
        return new SessionResult(true, Encoding.ASCII.GetString(result.Value).TrimEnd('\0'), result.Err, result.Requst, result.Response, result.TimeConsuming);
    }
    private static SessionResult FromResult(Result result) => new(result.IsSucceed, Error: result.IsSucceed ? null : result.Err,
        Request: result.Requst, Response: result.Response, ElapsedMs: result.TimeConsuming);
    private static SessionResult ToSession<T>(Result<T> result) => new(result.IsSucceed, result.Value,
        result.IsSucceed ? null : result.Err, result.Requst, result.Response, result.TimeConsuming);
}

internal sealed class SimulationSession : IProtocolSession
{
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random _random = new();
    private bool _connected;
    public SimulationSession(DeviceProfile profile) { }
    public bool Connected => _connected;
    public Task<SessionResult> ConnectAsync(CancellationToken cancellationToken = default) { _connected = true; return Task.FromResult(new SessionResult(true)); }
    public Task<SessionResult> DisconnectAsync(CancellationToken cancellationToken = default) { _connected = false; return Task.FromResult(new SessionResult(true)); }
    public Task<SessionResult> ReadAsync(TagPoint tag, CancellationToken cancellationToken = default)
    {
        if (!_connected) return Task.FromResult(new SessionResult(false, Error: "模拟设备未连接"));
        var seed = _values.TryGetValue(tag.Id, out var current) ? current : 20 + _random.NextDouble() * 10;
        var next = seed + Math.Sin(DateTime.Now.Ticks / 10_000_000d) * .15 + (_random.NextDouble() - .5) * .08;
        _values[tag.Id] = next;
        object value = tag.DataType switch
        {
            TagDataType.Bool => next > 20,
            TagDataType.Int16 => (short)Math.Round(next),
            TagDataType.UInt16 => (ushort)Math.Max(0, Math.Round(next)),
            TagDataType.Int32 => (int)Math.Round(next * 10),
            TagDataType.UInt32 => (uint)Math.Max(0, Math.Round(next * 10)),
            TagDataType.Float => (float)next,
            TagDataType.Double => next,
            TagDataType.String => $"SIM-{next:0.00}",
            _ => next
        };
        return Task.FromResult(new SessionResult(true, value, ElapsedMs: 1.2));
    }
    public Task<SessionResult> WriteAsync(TagPoint tag, string value, CancellationToken cancellationToken = default)
    {
        if (!_connected) return Task.FromResult(new SessionResult(false, Error: "模拟设备未连接"));
        if (double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)) _values[tag.Id] = number;
        return Task.FromResult(new SessionResult(true, value, ElapsedMs: 0.8));
    }
    public Task<SessionResult> SendRawAsync(byte[] payload, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SessionResult(true, payload, Request: Convert.ToHexString(payload), Response: "53 49 4D 2D 4F 4B", ElapsedMs: .5));
    public void Dispose() => _connected = false;
}
