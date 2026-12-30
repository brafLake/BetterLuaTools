using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class TornWriteTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-torn-").FullName;

    [Theory]
    [InlineData(true)]  // "Auto Update Apps" on: the lua is rewritten
    [InlineData(false)] // off: it is copied
    public void AFailedLuaWriteKeepsTheOldLua(bool autoUpdate)
    {
        string plug = Path.Combine(_root, "config", "stplug-in");
        Directory.CreateDirectory(plug);
        File.WriteAllText(Path.Combine(_root, "steam.exe"), "");
        string live = Path.Combine(plug, "42.lua"), incoming = Path.Combine(_root, "42.lua");
        string old = "addappid(42)\n" + new string('-', 8000);
        File.WriteAllText(live, old);
        File.WriteAllText(incoming, "addappid(42)\n-- new\n" + new string('-', 200000));
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root, AutoUpdateApps = autoUpdate };
        var installer = new LuaInstaller(new SteamService(settings), settings, new CacheService(Path.Combine(_root, "cache")),
            new LuaVault(() => plug, Path.Combine(_root, "vault")));

        // A write that fails after the file was opened, as on a full disk: stood in for by a byte-range lock.
        using (var other = new FileStream(live, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            other.Lock(4096, 1_000_000);
            installer.InstallLuaFile(incoming, 42);
        }

        Assert.Equal(old, File.ReadAllText(live));
        Assert.Empty(Directory.GetFiles(plug, "*.tmp"));
    }

    /// <summary>Sends the first bytes of the file and stalls.</summary>
    private sealed class Stalls : HttpMessageHandler
    {
        public readonly TaskCompletionSource Sent = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Half(Sent)) });
    }

    private sealed class Half(TaskCompletionSource sent) : MemoryStream(new byte[10])
    {
        private bool _done;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (!_done) { _done = true; "HALF"u8.CopyTo(buffer.Span); return 4; }
            sent.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task HalfADownloadNeverTakesTheFilesName()
    {
        var stalls = new Stalls();
        var gh = new GithubProxy();
        typeof(GithubProxy).GetField("_http", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(gh, new HttpClient(stalls));
        string dest = Path.Combine(_root, "tool.exe");

        using var closing = new CancellationTokenSource();
        var download = gh.DownloadAsync("https://example.invalid/tool.exe", dest, null, closing.Token);
        await stalls.Sent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // What a killed process leaves behind is what is on disk right now.
        Assert.False(File.Exists(dest));

        closing.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
        Assert.False(File.Exists(dest));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
