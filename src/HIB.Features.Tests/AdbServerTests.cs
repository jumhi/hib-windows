using HIB.Features.Adb;
using Xunit;

namespace HIB.Features.Tests;

/// <summary>The one adb server of a PC belongs to everybody: H.I.B ends it only when nobody uses it.</summary>
public class AdbServerTests
{
    const int Server = 100, Studio = 200, Scrcpy = 300;
    static TcpRow Listen(int pid, int port) => new(pid, port, 0, true, true);
    /// <summary>Both ends of a connection within this PC.</summary>
    static TcpRow[] Pair(int from, int fromPort, int to, int toPort) => [new(from, fromPort, toPort, true, false), new(to, toPort, fromPort, true, false)];

    [Fact]
    public void Who_uses_the_server_is_read_from_the_connections()
    {
        Assert.Equal((null, null), AdbServer.Read([Listen(Studio, 63342)]));
        TcpRow[] alone = [Listen(Server, 5037), .. Pair(Server, 50001, Server, 50002), new(Server, 50100, 42789, false, false), .. Pair(Studio, 51000, 900, 443)];
        Assert.Equal((Server, null), AdbServer.Read(alone)); // its talk with itself and with the phone isn't somebody
        Assert.Equal((Server, Studio), AdbServer.Read([.. alone, .. Pair(Studio, 52000, Server, 5037)]));
        Assert.Equal((Server, Scrcpy), AdbServer.Read([.. alone, .. Pair(Server, 53000, Scrcpy, 27183)])); // the picture goes through it
        Assert.Equal((Server, null), AdbServer.Read([.. alone, .. Pair(0, 52000, Server, 5037)])); // closing
        Assert.True(AdbServer.Has("PATH=C:\\\0ADB_TCP_KEEPALIVE_INTERVAL=60\0", ProcessRunner.AdbKeepAliveVariable));
        Assert.False(AdbServer.Has("PATH=C:\\ADB_TCP_KEEPALIVE_INTERVAL=60\0X=1", ProcessRunner.AdbKeepAliveVariable));
        if (!OperatingSystem.IsWindows()) Assert.Equal(AdbServerState.None, AdbServer.Look());
    }

    static (AdbService Adb, FakeAdb Fake) Make(AdbServerState state)
    {
        var fake = new FakeAdb { Handler = args => FakeAdb.Ok(args[0] == "connect" ? "connected to " + args[1] : "") };
        var adb = fake.Service();
        adb.ConnectPause = TimeSpan.Zero;
        adb.LookAtServer = () => state;
        return (adb, fake);
    }

    [Theory]
    [InlineData(true, true, null, false)]        // H.I.B's own
    [InlineData(false, null, null, false)]       // none: H.I.B's command starts it
    [InlineData(true, false, null, true)]        // somebody else's, nobody uses it
    [InlineData(true, null, null, true)]         // can't be known
    [InlineData(true, false, "studio64", false)] // in use
    [InlineData(true, null, "scrcpy", false)]
    public async Task A_strange_server_is_started_anew_once_before_the_first_connect_and_only_when_nobody_uses_it(bool running, bool? keepAlive, string? usedBy, bool anew)
    {
        var (adb, fake) = Make(new(running, keepAlive, usedBy));
        Assert.True((await adb.ConnectAsync("10.0.0.5", ["42789"])).Success);
        Assert.Equal(anew ? ["kill-server", "start-server", "connect 10.0.0.5:42789"] : ["connect 10.0.0.5:42789"], fake.Commands);
        Assert.Equal(usedBy is not null, adb.ConsoleLog.Contains($"is in use ({usedBy}), so it stays"));
        await adb.ConnectAsync("10.0.0.5", ["42789"]); // once per run
        Assert.Equal(anew ? 1 : 0, fake.Commands.Count(c => c == "kill-server"));
    }

    [Fact]
    public async Task Nothing_ends_a_server_that_is_in_use()
    {
        var (adb, fake) = Make(new(true, true, "studio64"));
        Assert.False(await adb.RestartServerAsync());
        adb.AlwaysKillAdbBeforeConnect = true;
        Assert.True((await adb.ConnectAsync("10.0.0.5", ["42789"], killServer: true)).Success);
        Assert.Equal(["connect 10.0.0.5:42789"], fake.Commands);
        Assert.Contains("in use (studio64), so it isn't ended", adb.ConsoleLog);
    }
}
