using System.Net;
using System.Net.Sockets;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class Rev3ListenerTests
{
    [Fact]
    public void A_port_another_program_holds_asks_for_no_address_reservation()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            bool reserved = false;
            var error = Assert.Throws<HttpListenerException>(() =>
                HttpServerService.Listen($"http://127.0.0.1:{port}/", _ => reserved = true));
            Assert.NotEqual(5, error.ErrorCode);
            Assert.False(reserved);
        }
        finally { other.Stop(); }
    }

    // Why the retry after a reservation takes a new listener.
    [Fact]
    public void A_listener_that_failed_to_start_cannot_be_started_again()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{((IPEndPoint)other.LocalEndpoint).Port}/");
        try { Assert.Throws<HttpListenerException>(listener.Start); }
        finally { other.Stop(); }
        Assert.Throws<ObjectDisposedException>(listener.Start);
    }
}
