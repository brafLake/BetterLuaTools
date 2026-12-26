using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class SteamUpdateAndRyuuTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-compat").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Fake(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(reply(r));
        }
    }

    private static HttpResponseMessage Reply(HttpStatusCode code, string body = "") =>
        new(code) { Content = new StringContent(body) };

    private void PutSteam(string content)
    {
        File.WriteAllText(Path.Combine(_root, "steamclient64.dll"), "client" + content);
        File.WriteAllText(Path.Combine(_root, "steamui.dll"), "ui" + content);
    }

    [Fact]
    public async Task StoresPublishedFilesOnceAndThenStaysOffTheNetwork()
    {
        PutSteam("1");
        var fake = new Fake(_ => Reply(HttpStatusCode.OK, "a = 1"));
        var service = new SteamCompatibilityService(new HttpClient(fake));
        Assert.Equal(SteamCompat.Supported, await service.CheckAsync(_root, default));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_root, "opensteamtool"), "*.toml", SearchOption.AllDirectories).Length);
        Assert.Equal(SteamCompat.Supported, await service.CheckAsync(_root, default));
        Assert.Equal(3, fake.Calls);
    }

    [Fact]
    public async Task TellsMissingSupportFromBeingOffline()
    {
        PutSteam("2");
        Assert.Equal(SteamCompat.Waiting, await new SteamCompatibilityService(
            new HttpClient(new Fake(_ => Reply(HttpStatusCode.NotFound)))).CheckAsync(_root, default));
        Assert.Equal(SteamCompat.Unknown, await new SteamCompatibilityService(
            new HttpClient(new Fake(_ => throw new HttpRequestException("offline")))).CheckAsync(_root, default));
        Assert.Equal(SteamCompat.Unknown, await new SteamCompatibilityService(
            new HttpClient(new Fake(_ => Reply(HttpStatusCode.OK, "<html a=1>login</html>")))).CheckAsync(_root, default));
        Assert.False(Directory.Exists(Path.Combine(_root, "opensteamtool")));
    }

    [Fact]
    public void AnnouncesEachStateOnce()
    {
        var s = new SteamCompatibilityService(new HttpClient());
        Assert.Null(s.NextNotice(SteamCompat.Supported, "A", true)); // the normal case says nothing
        Assert.NotNull(s.NextNotice(SteamCompat.Waiting, "B", true));
        Assert.Null(s.NextNotice(SteamCompat.Waiting, "B", true));
        Assert.Null(s.NextNotice(SteamCompat.Unknown, "B", true));
        Assert.NotNull(s.NextNotice(SteamCompat.Supported, "B", true));
        Assert.Null(s.NextNotice(SteamCompat.Supported, "B", true));
        Assert.NotNull(s.NextNotice(SteamCompat.Waiting, "C", true));
        Assert.Null(s.NextNotice(SteamCompat.Supported, "C", false)); // Steam closed: next start is enough
    }

    [Theory]
    [InlineData("old lua")]
    [InlineData(null)] // the fix added the game
    public void AFixThatFailsHalfwayPutsThePreviousLuaBack(string? before)
    {
        string lua = Path.Combine(_root, "42.lua");
        if (before is not null) File.WriteAllText(lua, before);
        var guard = new FixPinGuard(lua);
        Assert.False(guard.Rollback()); // nothing installed yet
        File.WriteAllText(lua, "pinned");
        guard.NoteInstalled();

        Assert.True(guard.Rollback());
        Assert.Equal(before, File.Exists(lua) ? File.ReadAllText(lua) : null);
        Assert.False(guard.Rollback());

        Assert.True(guard.Reapply()); // retried from the Downloads page and worked
        Assert.Equal("pinned", File.ReadAllText(lua));
    }

    [Fact]
    public void RollbackLeavesALuaChangedByTheUserAlone()
    {
        string lua = Path.Combine(_root, "42.lua");
        File.WriteAllText(lua, "old");
        var guard = new FixPinGuard(lua);
        File.WriteAllText(lua, "pinned");
        guard.NoteInstalled();
        File.WriteAllText(lua, "mine");
        Assert.False(guard.Rollback());
        Assert.Equal("mine", File.ReadAllText(lua));
    }

    [Fact]
    public void RyuuOnlineFixesJoinTheLuaToolsOnlineFixFilter()
    {
        var online = new DenuvoTag { Id = "uuid-1", Name = "Online Fix", Slug = "online-fix" };
        var listing = new DenuvoListingsResponse
        {
            Games = [new DenuvoGameListing { AppId = "10", Name = "Ten", FixCount = 1 }],
            Tags = [online],
        };
        var ryuu = new Dictionary<long, List<RyuuFixEntry>>
        {
            [10] = [new RyuuFixEntry { Filename = "Ten.zip", Badges = ["Online", "Tested"] }],
            [20] = [new RyuuFixEntry { Filename = "Twenty.zip", GameName = "Twenty", Badges = ["Online"] }],
        };
        var merged = RyuuFixes.Merge(listing, ryuu);
        Assert.Equal(2, merged.Games.Count);
        Assert.Equal(2, merged.Games[0].FixCount);
        Assert.Equal("Twenty", merged.Games[1].Name);
        Assert.All(merged.Games, g => Assert.Contains(g.Tags, t => t.Id == "uuid-1"));
        Assert.Equal(["uuid-1", "tested"], merged.Tags.Select(t => t.Id));
        Assert.Equal(2, RyuuFixes.Merge(null, ryuu).Games.Count); // lua.tools down
    }
}
