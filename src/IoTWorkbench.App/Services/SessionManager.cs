using IoTWorkbench.Models;

namespace IoTWorkbench.Services;

public sealed class SessionManager : IDisposable
{
    private readonly Dictionary<string, IProtocolSession> _sessions = new();

    public int Count => _sessions.Count;

    public bool TryGet(string deviceId, out IProtocolSession session) =>
        _sessions.TryGetValue(deviceId, out session!);

    public async Task<SessionResult> ConnectAsync(DeviceProfile device, CancellationToken cancellationToken = default)
    {
        Invalidate(device.Id);

        IProtocolSession session;
        try
        {
            session = ProtocolSessionFactory.Create(device);
        }
        catch (Exception ex)
        {
            return new SessionResult(false, Error: ex.Message);
        }

        var result = await session.ConnectAsync(cancellationToken);
        if (!result.IsSuccess || !session.Connected)
        {
            session.Dispose();
            return new SessionResult(false, Error: result.Error ?? "连接未建立", Request: result.Request, Response: result.Response, ElapsedMs: result.ElapsedMs);
        }

        _sessions[device.Id] = session;
        return result;
    }

    public async Task DisconnectAsync(string deviceId)
    {
        if (!_sessions.Remove(deviceId, out var session)) return;
        try { await session.DisconnectAsync(); } catch { /* 断开失败仍需释放资源 */ }
        try { session.Dispose(); } catch { }
    }

    public void Invalidate(string deviceId)
    {
        if (!_sessions.Remove(deviceId, out var session)) return;
        try { session.Dispose(); } catch { }
    }

    public void Dispose()
    {
        foreach (var id in _sessions.Keys.ToList()) Invalidate(id);
    }
}
