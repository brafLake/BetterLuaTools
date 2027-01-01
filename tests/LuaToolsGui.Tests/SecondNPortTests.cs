using System.Net;
using System.Net.Sockets;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SecondNPortTests
{
    [Fact]
    public async Task The_address_is_taken_once_the_other_program_lets_go()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        int port = ((IPEndPoint)other.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var waiting = HttpServerService.ListenWhenFreeAsync($"http://127.0.0.1:{port}/", TimeSpan.FromMilliseconds(50), cts.Token);
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);
        other.Stop();

        using var listener = await waiting;
        Assert.True(listener?.IsListening);
    }

    [Fact]
    public async Task Closing_the_program_ends_the_wait()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            Assert.Null(await HttpServerService.ListenWhenFreeAsync(
                $"http://127.0.0.1:{((IPEndPoint)other.LocalEndpoint).Port}/", TimeSpan.FromMilliseconds(30), cts.Token));
        }
        finally { other.Stop(); }
    }
}
