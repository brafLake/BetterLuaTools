using System.IO;
using System.Net;
using System.Net.Http;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Answers requests from a function and counts them.</summary>
internal sealed class FakeServer(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public int Requests;
    public HttpClient Client() => new(this, disposeHandler: false);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Requests);
        return Task.FromResult(answer(request));
    }
    public static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    public static HttpResponseMessage Jpeg()
    {
        var bytes = new byte[2000];
        (bytes[0], bytes[1], bytes[2]) = (0xFF, 0xD8, 0xFF);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }
}

public class SteamArtAndDetailsTests
{
    private const string Portal =
        """{"220":{"success":true,"data":{"steam_appid":220,"name":"Half-Life 2","header_image":"https://cdn/x.jpg","release_date":{"date":"Q4 2024"}}}}""";
    private const string Nothing = """{"220":{"success":false}}""";

    private static SteamAppInfoCache Details(TempDir dir, FakeServer server) => new(
        new CacheService(dir.Path), NullLogger<SteamAppInfoCache>.Instance, Path.Combine(dir.Path, "details"), server.Client());

    [Fact]
    public async Task ARememberedMissIsNotAnAnswer()
    {
        using var dir = new TempDir();
        var details = Details(dir, new FakeServer(_ => FakeServer.Json(Portal)));
        Assert.Null(details.GetCached(220)); // the grid asked before the details existed
        Assert.Equal("Half-Life 2", (await details.ResolveAsync(220))?.Name);
        Assert.Equal("Half-Life 2", details.GetCached(220)?.Name);
    }

    [Fact]
    public async Task ATruncatedBlobIsFetchedAgain()
    {
        using var dir = new TempDir();
        var server = new FakeServer(_ => FakeServer.Json(Portal));
        Directory.CreateDirectory(Path.Combine(dir.Path, "details"));
        File.WriteAllText(Path.Combine(dir.Path, "details", "220.json"), """{"steam_appid":220,"name":"Half""");
        var details = Details(dir, server);
        Assert.False(details.HasFullDetails(220));
        Assert.True(await details.EnsureFullDetailsAsync(220));
        Assert.Equal("Half-Life 2", details.GetGameDetails(220)?.Name);
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public async Task NothingInTheStoreIsBelievedForAWhileNotForever()
    {
        using var dir = new TempDir();
        string answer = Nothing;
        var server = new FakeServer(_ => FakeServer.Json(answer));
        var details = Details(dir, server);
        Assert.Null(await details.ResolveAsync(220));
        Assert.Null(await details.ResolveAsync(220));
        Assert.Equal(1, server.Requests);
        Assert.NotNull(details.GetFilterData(220)); // looked up, so not counted as "still fetching"

        answer = Portal; // the game is back in the store
        File.SetLastWriteTimeUtc(Path.Combine(dir.Path, "details", "220.json"), DateTime.UtcNow.AddDays(-8));
        Assert.Equal("Half-Life 2", (await details.ResolveAsync(220))?.Name);
        Assert.Equal(new DateTime(2024, 10, 1), details.GetFilterData(220)?.ReleaseDate);
    }

    [Theory]
    [InlineData("24 Feb, 2022", 2022, 2, 24)]
    [InlineData("Feb 24, 2022", 2022, 2, 24)]
    [InlineData("Q1 2024", 2024, 1, 1)]
    [InlineData("Q4 2024", 2024, 10, 1)]
    [InlineData("2024 Q3", 2024, 7, 1)]
    [InlineData("2022", 2022, 1, 1)]
    public void ReleaseDatesSortWhereTheyBelong(string text, int year, int month, int day) =>
        Assert.Equal(new DateTime(year, month, day), SteamAppInfoCache.ParseReleaseDate(text));

    [Theory]
    [InlineData("Coming soon")]
    [InlineData("24 Feb")] // no year: must not become this year
    [InlineData("")]
    [InlineData(null)]
    public void NoYearIsNoDate(string? text) => Assert.Null(SteamAppInfoCache.ParseReleaseDate(text));

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.NotFound, true)]
    public async Task OnlyAnAbsentCoverIsGivenUpOn(HttpStatusCode imageAnswer, bool gaveUp)
    {
        using var dir = new TempDir();
        var details = Details(dir, new FakeServer(_ => FakeServer.Json(Portal)));
        var covers = new CoverCache(dir.File("covers"), new FakeServer(_ => new HttpResponseMessage(imageAnswer)).Client());
        Assert.Null(await LuaTileViewModel.ResolveCoverFileAsync(220, details, covers));
        Assert.Equal(gaveUp, covers.IsKnownMissing(220));
    }

    [Fact]
    public async Task ACoverIsDownloadedOnceAndSurvivesACallerGivingUp()
    {
        using var dir = new TempDir();
        var go = new TaskCompletionSource<HttpResponseMessage>();
        int requests = 0;
        var covers = new CoverCache(dir.File("covers"), new HttpClient(new Slow(() => { requests++; return go.Task; })));
        using var cts = new CancellationTokenSource();
        var first = covers.EnsureAsync(220, "https://cdn/x.jpg", cts.Token);
        var second = covers.EnsureAsync(220, "https://cdn/x.jpg");
        cts.Cancel();
        Assert.Null(await first);
        go.SetResult(FakeServer.Jpeg());
        Assert.Equal(dir.File(Path.Combine("covers", "220.jpg")), await second);
        Assert.Equal(1, requests);
        Assert.Single(Directory.GetFiles(dir.File("covers"))); // no temp file left behind
    }

    private sealed class Slow(Func<Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer();
    }
}
