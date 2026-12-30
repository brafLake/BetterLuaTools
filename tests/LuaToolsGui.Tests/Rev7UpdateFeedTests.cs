using System.Net;
using System.Net.Sockets;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class Rev7UpdateFeedTests
{
    [Fact]
    public async Task AServerThatNeverAnswersDoesNotHoldTheUpdateCheck()
    {
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // accepts the connection (backlog) and never says anything
        var before = ProxiedFileDownloader.AnswerLimit;
        ProxiedFileDownloader.AnswerLimit = TimeSpan.FromMilliseconds(300);
        try
        {
            string url = $"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/feed";
            var check = new ProxiedFileDownloader().DownloadString(url);
            Assert.Same(check, await Task.WhenAny(check, Task.Delay(10_000)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check);
        }
        finally
        {
            ProxiedFileDownloader.AnswerLimit = before;
            silent.Stop();
        }
    }
}
