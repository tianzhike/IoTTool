using IoTWorkbench.Models;
using IoTWorkbench.Services;
using Xunit;

namespace IoTWorkbench.Tests;

public sealed class SessionManagerTests
{
    [Fact]
    public async Task Connect_CreatesSession_AndInvalidateDisposesIt()
    {
        using var manager = new SessionManager();
        var device = new DeviceProfile { Name = "sim", Protocol = DeviceProtocol.Simulation };

        var result = await manager.ConnectAsync(device);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, manager.Count);
        Assert.True(manager.TryGet(device.Id, out var session));
        Assert.True(session.Connected);
        device.IsConnected = true;

        manager.Invalidate(device.Id);
        Assert.Equal(0, manager.Count);
        Assert.False(manager.TryGet(device.Id, out _));
    }

    [Fact]
    public async Task Disconnect_RemovesAndDisposesSession()
    {
        using var manager = new SessionManager();
        var device = new DeviceProfile { Name = "sim", Protocol = DeviceProtocol.Simulation };
        await manager.ConnectAsync(device);

        await manager.DisconnectAsync(device.Id);

        Assert.Equal(0, manager.Count);
        Assert.False(manager.TryGet(device.Id, out _));
    }
}
