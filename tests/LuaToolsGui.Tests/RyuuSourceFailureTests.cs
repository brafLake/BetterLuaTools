using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class RyuuSourceFailureTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("ryuu-source-test-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class SourceHandler(HttpStatusCode? status) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            if (status is null) throw new HttpRequestException("simulated offline");
            return Task.FromResult(new HttpResponseMessage(status.Value)
            {
                Content = new StringContent("{\"Standard\":\"available\"}")
            });
        }
    }

    // Exercise the actual source client and retry path without any network, credentials, Steam,
    // application-data files or downloads. The synthetic key is only an in-memory flag.
    private (PluginAddService Service, SettingsService Settings, SourceHandler Handler) Create(HttpStatusCode? status, bool key, string mode)
    {
        var settings = new SettingsService(_root) { RyuuMode = mode };
        if (key)
            typeof(SettingsService).GetField("_ryuuKey", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(settings, "synthetic-test-key");
        var handler = new SourceHandler(status);
        var api = new LuaToolsApiClient(null!, null!, null!);
        typeof(LuaToolsApiClient).GetField("_http", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(api, new HttpClient(handler));
        return (new PluginAddService(api, null!, settings, null!, null!, null!, null!, null!), settings, handler);
    }

    private static Task<Dictionary<string, string>> Check(PluginAddService service, SettingsService settings) =>
        RyuuSourceProbe.CheckAsync(() =>
            (Task<Dictionary<string, string>>)typeof(PluginAddService)
                .GetMethod("CheckSourcesWithTimeoutAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(service, [42L])!, settings);

    [Theory]
    [InlineData("fallback")]
    [InlineData("primary")]
    public async Task TransientFailureLeavesRoomForConfiguredRyuu(string mode)
    {
        var (service, settings, handler) = Create(HttpStatusCode.ServiceUnavailable, key: true, mode);
        var rows = await Check(service, settings);
        var row = Assert.Single(rows);
        Assert.Equal("Ryuu", row.Key);
        Assert.Equal("available", row.Value);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task NetworkAndTransientHttpFailuresKeepOnlyConfiguredRyuu(HttpStatusCode? status)
    {
        var (service, settings, handler) = Create(status, key: true, "fallback");
        var rows = await Check(service, settings);
        Assert.Equal("available", rows["Ryuu"]);
        Assert.Single(rows);
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(false, "fallback")]
    [InlineData(true, "off")]
    public async Task NoConfiguredProviderPreservesFailure(bool key, string mode)
    {
        var (service, settings, handler) = Create(null, key, mode);
        await Assert.ThrowsAsync<HttpRequestException>(() => Check(service, settings));
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AccessDeniedIsStillReported(HttpStatusCode status)
    {
        var (service, settings, _) = Create(status, key: true, "fallback");
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => Check(service, settings));
        Assert.Equal(status, failure.StatusCode);
    }

    [Fact]
    public async Task SuccessfulSourcesArePreserved()
    {
        var (service, settings, handler) = Create(HttpStatusCode.OK, key: true, "fallback");
        var rows = await Check(service, settings);
        Assert.Equal("available", rows["Standard"]);
        Assert.Equal("available", rows["Ryuu"]);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task CancelledProbeDoesNotTurnIntoAnAvailableSource()
    {
        var (_, settings, _) = Create(HttpStatusCode.OK, key: true, "fallback");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RyuuSourceProbe.CheckAsync(
            () => Task.FromCanceled<Dictionary<string, string>>(new CancellationToken(true)), settings));
    }

    [Fact]
    public async Task DisabledProviderRemainsUnavailableOnSuccessfulProbe()
    {
        var (service, settings, _) = Create(HttpStatusCode.OK, key: true, "off");
        var rows = await Check(service, settings);
        Assert.Equal("available", rows["Standard"]);
        Assert.Equal("unavailable", rows["Ryuu"]);
    }
}
