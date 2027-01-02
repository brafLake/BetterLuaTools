using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class StalledConnectionTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-stall-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Gives a few bytes, then nothing, without ever closing.</summary>
    private sealed class Silent : MemoryStream
    {
        private bool _done;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_done) { _done = true; "HALF"u8.CopyTo(buffer.Span); return 4; }
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    private static HttpResponseMessage Dead() => new(HttpStatusCode.OK) { Content = new StreamContent(new Silent()) };

    [Fact]
    public async Task ADeadConnectionFailsAndLeavesNothingBehind()
    {
        string name = Guid.NewGuid().ToString("N") + ".zip";
        await Assert.ThrowsAsync<IOException>(() => HttpFileDownloader
            .SaveResponseAsync(Dead(), name, null, default, TimeSpan.FromMilliseconds(100)).WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Empty(Directory.GetFiles(HttpFileDownloader.StagingFolder, name, SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ADeadConnectionToGithubTriesTheNextMirror()
    {
        var gh = new GithubProxy { StallLimit = TimeSpan.FromMilliseconds(100) };
        typeof(GithubProxy).GetField("_http", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(gh, new HttpClient(
            new FakeServer(r => r.RequestUri!.Host == "github.com" ? Dead() : new(HttpStatusCode.OK) { Content = new StringContent("whole") })));
        string dest = Path.Combine(_root, "tool.zip");
        await gh.DownloadAsync("https://github.com/a/b/releases/download/1/tool.zip", dest, null).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("whole", File.ReadAllText(dest));
    }

    [Fact]
    public void ALaterUpdateDoesNotForgetWhatMillenniumGetsBack()
    {
        var first = new Dictionary<string, List<string>> { ["config.json"] = ["luatools enabled"] };
        Assert.Equal(["luatools enabled"], PluginInstallerService.Merge(first, [])!["config.json"]);
        Assert.Equal(["luatools enabled"], PluginInstallerService.Merge(first, null)!["config.json"]);
        Assert.Null(PluginInstallerService.Merge(null, null));
    }
}
