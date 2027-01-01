using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Windows.Threading;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>The fix button of the store, through the program's own routes. The server and the folders are made up.</summary>
public sealed class FixFromStoreTests : IDisposable
{
    private const long AppId = 4294900001;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private sealed class Server : HttpMessageHandler
    {
        public volatile bool RefusesManifest;
        public byte[] Zip = [];
        public int Downloads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            string url = r.RequestUri!.AbsoluteUri;
            if (url.Contains("/api/denuvo/download"))
            {
                Interlocked.Increment(ref Downloads);
                bool manifest = url.EndsWith("slot=manifest");
                return Task.FromResult(manifest && RefusesManifest
                    ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") }
                    : Ok(new StringContent($"{{\"url\":\"https://example.test/file/{(manifest ? "manifest" : "fix")}\"}}")));
            }
            if (url.EndsWith("/file/manifest")) return Task.FromResult(Ok(new StringContent($"addappid({AppId})\n-- pinned\n")));
            if (url.EndsWith("/file/fix")) return Task.FromResult(Ok(new ByteArrayContent(Zip)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        }
        private static HttpResponseMessage Ok(HttpContent c) => new(HttpStatusCode.OK) { Content = c };
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type t) => all.FirstOrDefault(t.IsInstanceOfType);
    }

    private readonly TempDir _dir = new();
    private readonly Server _server = new();
    private readonly Dispatcher _ui;
    private readonly DownloadQueue _queue;
    private readonly HttpServerService _http;
    private readonly string _game;
    private readonly TaskCompletionSource _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static string FixCache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LuaToolsGui", "fixcache", AppId.ToString());

    public FixFromStoreTests()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ui = ready.Task.WaitAsync(Limit).GetAwaiter().GetResult();

        string apps = Path.Combine(_dir.Path, "steamapps");
        _game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(_game);
        File.WriteAllText(Path.Combine(apps, $"appmanifest_{AppId}.acf"), $"\"appid\" \"{AppId}\" \"installdir\" \"TestGame\"");
        using (var zip = new MemoryStream())
        {
            using (var a = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            using (var w = new StreamWriter(a.CreateEntry("fixed.txt").Open())) w.Write("fixed");
            _server.Zip = zip.ToArray();
        }

        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        var steam = new SteamService(settings);
        Directory.CreateDirectory(steam.StPlugInDir!);
        var cache = new CacheService(_dir.Path);
        var vault = new LuaVault(() => steam.StPlugInDir, Path.Combine(_dir.Path, "vault"));
        var installer = new LuaInstaller(steam, settings, cache, vault);
        var library = new SteamLibraryService(steam);
        _queue = _ui.Invoke(() => new DownloadQueue(cache, NullLogger<DownloadQueue>.Instance));
        _ui.Invoke(() => _queue.StartAsync(default));
        var auth = new AuthService(Path.Combine(_dir.Path, "auth.dat"), _server);
        Set(auth, "_accessToken", "synthetic");
        Set(auth, "_refreshToken", "synthetic");
        Set(auth, "_expiresAt", DateTimeOffset.UtcNow.AddHours(1));
        var api = new LuaToolsApiClient(auth, null!, null!);
        Set(api, "_http", new HttpClient(_server) { BaseAddress = new Uri("https://example.test") });
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _dir.Path);
        var jobs = new ManifestJobFactory(api, null!, settings, installer, library,
            new CoverCache(Path.Combine(_dir.Path, "covers"), new HttpClient(_server)),
            new ToastService(), null!, null!, null!, index, vault);
        _http = new HttpServerService(installer, steam, cache, new Services(api, library, _queue, jobs, settings),
            NullLogger<HttpServerService>.Instance);
        Set(_http, "_fixLookup", new DenuvoFixLookup(async (_, _) =>
        {
            await _answer.Task;
            return new DenuvoFixesResponse { Fixes = [new DenuvoFix
                { Id = "lua-1", Title = "Fix", HasFix = true, HasManifest = true, ManifestFilename = $"{AppId}.lua", FixFilename = "fix.zip" }] };
        }));
    }

    public void Dispose()
    {
        _ui.Invoke(() => _queue.StopAsync(default));
        _ui.InvokeShutdown();
        if (Directory.Exists(FixCache)) Directory.Delete(FixCache, recursive: true); // only this made-up game's
        _dir.Dispose();
    }

    private static void Set(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    /// <summary>A real request, since the routes read their answer from one.</summary>
    private async Task<string> Call(string method)
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var listener = new HttpListener { Prefixes = { $"http://127.0.0.1:{port}/" } };
        listener.Start();
        using var client = new HttpClient();
        var sent = client.PostAsync($"http://127.0.0.1:{port}/", new StringContent("{\"fix\":\"lua-1\"}", Encoding.UTF8, "application/json"));
        var context = await listener.GetContextAsync().WaitAsync(Limit);
        var (_, body) = await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_http, [AppId, context.Request])!;
        context.Response.Close();
        await sent;
        return body;
    }

    private async Task<DownloadItem> Ended(DownloadKind kind, DownloadStatus status)
    {
        for (var until = DateTime.UtcNow + Limit; DateTime.UtcNow < until; await Task.Delay(20))
            if (_ui.Invoke(() => _queue.Items.FirstOrDefault(i => i.Job.Kind == kind && i.Status == status)) is { } item) return item;
        throw new TimeoutException($"{kind} never got to {status}");
    }

    [Fact]
    public async Task AFixTriedAgainFromDownloadsAlsoPutsItsFilesInTheGame()
    {
        _answer.SetResult();
        _server.RefusesManifest = true;
        Assert.Contains("\"success\":true", await Call("HandleApplyFix"));
        var failed = await Ended(DownloadKind.DenuvoManifest, DownloadStatus.Failed);
        Assert.False(File.Exists(Path.Combine(_game, "fixed.txt")));

        _server.RefusesManifest = false;
        _queue.Retry(failed);

        await Ended(DownloadKind.DenuvoFix, DownloadStatus.Completed);
        Assert.Equal("fixed", File.ReadAllText(Path.Combine(_game, "fixed.txt")));
    }

    [Fact]
    public async Task AFixPutsItsFilesInTheGameOnce()
    {
        _answer.SetResult();
        await Call("HandleApplyFix");
        await Ended(DownloadKind.DenuvoFix, DownloadStatus.Completed);
        await Task.Delay(200);
        Assert.Equal(2, _server.Downloads); // one for the lua, one for the files
    }

    [Fact]
    public async Task AFixCancelledWhileItIsStillLookedUpDoesNotStart()
    {
        var applying = Call("HandleApplyFix");
        await Task.Delay(300);
        await Call("HandleCancelFix");
        _answer.SetResult();

        Assert.Contains("cancelled", await applying);
        await Task.Delay(200);
        Assert.Equal(0, _server.Downloads);

        Assert.Contains("\"success\":true", await Call("HandleApplyFix")); // asking again works
        await Ended(DownloadKind.DenuvoFix, DownloadStatus.Completed);
    }
}
