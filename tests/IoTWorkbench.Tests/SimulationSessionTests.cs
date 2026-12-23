using IoTWorkbench.Models;
using IoTWorkbench.Services;
using Xunit;

namespace IoTWorkbench.Tests;

public sealed class SimulationSessionTests
{
    private static async Task<IProtocolSession> ConnectedSessionAsync()
    {
        var session = ProtocolSessionFactory.Create(new DeviceProfile { Name = "sim", Protocol = DeviceProtocol.Simulation });
        var result = await session.ConnectAsync();
        Assert.True(result.IsSuccess);
        Assert.True(session.Connected);
        return session;
    }

    [Fact]
    public async Task BoolWrite_PersistsAndRejectsInvalidValue()
    {
        using var session = await ConnectedSessionAsync();
        var tag = new TagPoint { Name = "开关", DataType = TagDataType.Bool };

        var writeTrue = await session.WriteAsync(tag, "true");
        Assert.True(writeTrue.IsSuccess);
        Assert.Equal(true, (await session.ReadAsync(tag)).Value);

        var writeFalse = await session.WriteAsync(tag, "0");
        Assert.True(writeFalse.IsSuccess);
        Assert.Equal(false, (await session.ReadAsync(tag)).Value);

        var invalid = await session.WriteAsync(tag, "not-a-bool");
        Assert.False(invalid.IsSuccess);
        Assert.Contains("不匹配", invalid.Error);
    }

    [Fact]
    public async Task StringWrite_IsPreservedAndTruncatedToLength()
    {
        using var session = await ConnectedSessionAsync();
        var tag = new TagPoint { Name = "批次", DataType = TagDataType.String, Length = 5 };

        var write = await session.WriteAsync(tag, "HELLO-WORLD");
        Assert.True(write.IsSuccess);
        Assert.Equal("HELLO", (await session.ReadAsync(tag)).Value);
    }

    [Fact]
    public async Task NumericWrite_IsStoredAndReadable()
    {
        using var session = await ConnectedSessionAsync();
        var tag = new TagPoint { Name = "寄存器", DataType = TagDataType.UInt16 };

        var write = await session.WriteAsync(tag, "42");
        Assert.True(write.IsSuccess);
        var read = await session.ReadAsync(tag);
        Assert.True(read.IsSuccess);
        var value = Assert.IsType<ushort>(read.Value);
        Assert.InRange(value, (ushort)40, (ushort)44);
    }

    [Fact]
    public async Task Session_RequiresConnection()
    {
        using var session = ProtocolSessionFactory.Create(new DeviceProfile { Protocol = DeviceProtocol.Simulation });
        var tag = new TagPoint { Name = "寄存器", DataType = TagDataType.UInt16 };

        Assert.False((await session.ReadAsync(tag)).IsSuccess);
        Assert.False((await session.WriteAsync(tag, "1")).IsSuccess);
        Assert.False((await session.SendRawAsync(new byte[] { 1, 2 })).IsSuccess);

        Assert.True((await session.ConnectAsync()).IsSuccess);
        var raw = await session.SendRawAsync(new byte[] { 0x01, 0x03 });
        Assert.True(raw.IsSuccess);
        Assert.Equal("53 49 4D 2D 4F 4B", raw.Response);

        Assert.True((await session.DisconnectAsync()).IsSuccess);
        Assert.False(session.Connected);
    }
}
