using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using LuaToolsGui.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>DLC added from inside Steam. Temp folders and a fake server only.</summary>
public sealed class DlcFromSteamTests : IDisposable
{
    private const long Base = 220, Dlc = 323140;
    private readonly TempDir _dir = new();
    public void Dispose() => _dir.Dispose();

    // The manifest backend has nothing under the DLC's own appid.
    private sealed class NoSources : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"Standard\":\"unavailable\"}")
            });
    }

    [Fact]
    public async Task AddingADlcFromItsStorePageTakesTheDlcPath()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { FastFetch = true, RyuuMode = "off" };
        var details = Path.Combine(_dir.Path, "details");
        Directory.CreateDirectory(details);
        File.WriteAllText(Path.Combine(details, $"{Dlc}.json"),
            "{\"type\":\"dlc\",\"name\":\"Some DLC\",\"steam_appid\":" + Dlc + ",\"fullgame\":{\"appid\":\"" + Base + "\"}}");
        var appInfo = new SteamAppInfoCache(new CacheService(_dir.Path), NullLogger<SteamAppInfoCache>.Instance,
            details, new HttpClient(new NoSources()));
        var auth = (AuthService)RuntimeHelpers.GetUninitializedObject(typeof(AuthService)); // guest
        var api = new LuaToolsApiClient(auth, appInfo, null!);
        typeof(LuaToolsApiClient).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(api, new HttpClient(new NoSources()));
        var service = new PluginAddService(api, null!, settings, auth, null!, null!, null!, null!) { WriteLog = _ => { } };

        service.Start(Dlc, "Some DLC"); // what POST /add/323140 does

        var state = service.GetState(Dlc)!;
        for (int i = 0; i < 500 && state.Error is null; i++) await Task.Delay(10);

        // The app's own Add page asks a guest to sign in for DLC unlocks.
        Assert.Equal(Resources.Strings.Add_SignIn_Dlc, state.Error);
    }

    [Fact]
    public async Task ADlcAlreadyUnlockedByTheBaseGameLuaIsReportedAsSuch()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        var steam = new SteamService(settings);
        var cache = new CacheService(_dir.Path);
        Directory.CreateDirectory(steam.StPlugInDir!);
        File.WriteAllText(Path.Combine(steam.StPlugInDir!, $"{Base}.lua"), $"addappid({Base})\naddappid({Dlc})\n");
        var installer = new LuaInstaller(steam, settings, cache,
            new LuaVault(() => steam.StPlugInDir, Path.Combine(_dir.Path, "vault")));
        var server = new HttpServerService(installer, steam, cache, null!, NullLogger<HttpServerService>.Instance);

        var (_, body) = await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod("HandleHas", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(server, [Dlc])!;

        Assert.Contains($"\"includedIn\":{Base}", body);
        Assert.Contains("\"installed\":false", body);
    }
}
