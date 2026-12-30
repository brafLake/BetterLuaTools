using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows.Threading;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second4LinkTests
{
    private sealed class Server : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.AbsoluteUri;
            if (url.Contains("appdetails"))
                return Text("{\"1001\":{\"success\":true,\"data\":{\"type\":\"dlc\",\"steam_appid\":1001,"
                    + "\"name\":\"Extra\",\"fullgame\":{\"appid\":\"220\",\"name\":\"Game\"}}}}");
            if (url.Contains("/api/dlc/info")) return Text("{\"haveCount\":1,\"missingCount\":0}");
            if (url.Contains("/api/dlc/")) return Text("addappid(1001)\n");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
        }

        private static Task<HttpResponseMessage> Text(string body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private static void Set(object target, string field, object value) =>
        target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

    [Fact]
    public async Task ASilentInstallLinkForADlcUnlocksIt()
    {
        using var dir = new TempDir();
        var server = new Server();
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var ui = await ready.Task;

        var settings = new SettingsService(Path.Combine(dir.Path, "settings")) { SteamPathOverride = dir.Path };
        var steam = new SteamService(settings);
        var cache = new CacheService(dir.Path);
        var vault = new LuaVault(() => steam.StPlugInDir, Path.Combine(dir.Path, "vault"));
        var installer = new LuaInstaller(steam, settings, cache, vault);
        var covers = new CoverCache(Path.Combine(dir.Path, "covers"), new HttpClient(server));
        var appInfo = new SteamAppInfoCache(cache, NullLogger<SteamAppInfoCache>.Instance,
            Path.Combine(dir.Path, "details"), new HttpClient(server));
        var queue = ui.Invoke(() => new DownloadQueue(cache, NullLogger<DownloadQueue>.Instance));
        await ui.Invoke(() => queue.StartAsync(default));
        var auth = new AuthService(Path.Combine(dir.Path, "auth.dat"), server);
        Set(auth, "_accessToken", "synthetic");
        Set(auth, "_refreshToken", "synthetic");
        Set(auth, "_expiresAt", DateTimeOffset.UtcNow.AddHours(1));
        var api = new LuaToolsApiClient(auth, appInfo, covers);
        Set(api, "_http", new HttpClient(server) { BaseAddress = new Uri("https://example.test") });
        var jobs = new ManifestJobFactory(api, null!, settings, installer, new SteamLibraryService(steam), covers,
            null!, null!, null!, null!, null!, vault);
        var view = new DownloadViewModel(api, null!, settings, auth, null!, installer, null!, appInfo,
            null!, null!, null!, queue, jobs);

        var said = new TaskCompletionSource<(string Message, bool Error)>();
        _ = ui.InvokeAsync(() => view.ProtocolInstall(1001, (message, error) => said.TrySetResult((message, error))));
        var (message, error) = await said.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.False(error, message);
        Assert.True(File.Exists(Path.Combine(steam.StPlugInDir!, "1001.lua")));
    }
}
