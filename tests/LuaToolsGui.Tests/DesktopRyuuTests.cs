using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class DesktopRyuuTests
{
    private sealed class SourceHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static async Task<(DownloadViewModel View, SourceHandler Handler)> Fetch(
        TempDir dir, HttpStatusCode status, string body, bool key, string mode)
    {
        var settings = new SettingsService(dir.Path) { RyuuMode = mode };
        // Simulate a configured key in memory. No credential is read or stored.
        if (key)
            typeof(SettingsService).GetField("_ryuuKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(settings, "synthetic-test-key");
        var auth = new AuthService();
        var api = new LuaToolsApiClient(auth, null!, null!);
        var handler = new SourceHandler(status, body);
        var http = new HttpClient(handler);
        typeof(LuaToolsApiClient).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(api, http);
        // All source checks use the fake handler. No Hubcap key is configured, so it is not called.
        var view = new DownloadViewModel(api, null!, settings, auth, null!, null!, null!, null!,
            null!, null!, null!, null!, null!);
        view.Details = new GameDetails { AppId = 42, Name = "Synthetic game" };
        await view.FetchCommand.ExecuteAsync(null);
        http.Dispose();
        return (view, handler);
    }

    [Theory]
    [InlineData("fallback")]
    [InlineData("primary")]
    public async Task ConfiguredRyuuRemainsVisibleWhenSourceCheckIsUnavailable(string mode)
    {
        using var dir = new TempDir();
        var (view, handler) = await Fetch(dir, HttpStatusCode.ServiceUnavailable, "{}", true, mode);
        Assert.True(view.SourcesLoaded);
        var row = Assert.Single(view.Sources, s => s.Name == "Ryuu");
        Assert.True(row.CanDownload);
        Assert.True(handler.Calls > 0);
    }

    [Theory]
    [InlineData("fallback")]
    [InlineData("primary")]
    public async Task ConfiguredRyuuDoesNotUseTheLegacyProbeStatus(string mode)
    {
        using var dir = new TempDir();
        var (view, _) = await Fetch(dir, HttpStatusCode.OK,
            "{\"Ryuu\":\"unavailable\",\"Standard\":\"available\"}", true, mode);
        var row = Assert.Single(view.Sources, s => s.Name == "Ryuu");
        Assert.True(row.CanDownload);
        Assert.Contains(view.Sources, s => s.Name == "Standard");
    }

    [Theory]
    [InlineData(false, "fallback")]
    [InlineData(true, "off")]
    public async Task DisabledOrUnconfiguredRyuuIsNotDownloadable(bool key, string mode)
    {
        using var dir = new TempDir();
        var (view, _) = await Fetch(dir, HttpStatusCode.OK,
            "{\"Ryuu\":\"available\",\"Standard\":\"available\"}", key, mode);
        Assert.DoesNotContain(view.Sources, s => s.Name == "Ryuu" && s.CanDownload);
    }

    [Fact]
    public async Task PrimaryModePlacesRyuuBeforeStandardSources()
    {
        using var dir = new TempDir();
        var (view, _) = await Fetch(dir, HttpStatusCode.OK,
            "{\"Standard\":\"available\"}", true, "primary");
        var available = view.Sources.Where(s => s.CanDownload).Select(s => s.Name).ToList();
        Assert.Equal("Ryuu", available[0]);
        Assert.Contains("Standard", available);
    }
}
