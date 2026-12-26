using System.IO;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>What the pages inside Steam are told about fixes, and removing a game.</summary>
public class FixesFromSteamTests
{
    private static DownloadItem Item(DownloadStatus status, string message = "") => new(new DownloadJob(
        DownloadKind.Manifest, "fix:1", 220, "Half-Life 2", "test", null,
        (_, _, _) => throw new NotSupportedException(), (_, _, _) => throw new NotSupportedException()))
    { Status = status, Message = message };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateRevertResponseKeepsNewApply(bool hadPreviousApply)
    {
        var jobs = new System.Collections.Concurrent.ConcurrentDictionary<string, BpmFixTracker>();
        const string key = "220:fix";
        if (hadPreviousApply) jobs[key] = new() { FixItem = Item(DownloadStatus.Completed) };
        jobs.TryGetValue(key, out var previous);
        var next = jobs[key] = new BpmFixTracker();
        HttpServerService.ForgetAfterRevert(jobs, key, previous);
        Assert.True(jobs.TryGetValue(key, out var current));
        Assert.Same(next, current);
    }

    [Fact]
    public void BetweenTheLuaAndTheFilesTheFixIsStillRunning()
    {
        var fix = new BpmFixTracker { ExpectsFix = true, ManifestItem = Item(DownloadStatus.Completed, "added") };
        Assert.True(fix.IsActive);
        Assert.Equal("running", fix.Status().Status);
        Assert.False(fix.Status().Ok);

        fix.FixItem = Item(DownloadStatus.Completed, "applied");
        Assert.False(fix.IsActive);
        Assert.Equal(("done", true, "applied"), (fix.Status().Status, fix.Status().Ok, fix.Status().Message));
    }

    [Fact]
    public void AFixThatIsOnlyALuaIsDoneWithIt()
    {
        var fix = new BpmFixTracker { ManifestItem = Item(DownloadStatus.Completed, "added") };
        Assert.False(fix.IsActive);
        Assert.Equal("done", fix.Status().Status);
    }

    [Fact]
    public void AnAcceptedFixIsActiveBeforeItIsQueued()
    {
        var fix = new BpmFixTracker();
        Assert.True(fix.IsActive);
        fix.Cancelled = true;
        Assert.False(fix.IsActive);
    }

    [Theory]
    [InlineData(true, false, "cancelled")]
    [InlineData(false, true, "error")]
    public void AChainThatWillNotGoOnIsNotReportedAsRunning(bool cancelled, bool failed, string expected)
    {
        var fix = new BpmFixTracker
        {
            ExpectsFix = true, Cancelled = cancelled, ChainFailed = failed,
            ManifestItem = Item(DownloadStatus.Completed),
        };
        Assert.False(fix.IsActive);
        Assert.Equal(expected, fix.Status().Status);
    }

    [Theory]
    [InlineData(DownloadStatus.Failed, "error")]
    [InlineData(DownloadStatus.Cancelled, "cancelled")]
    public void WithoutItsLuaTheFilesNeverFollow(DownloadStatus lua, string expected)
    {
        var fix = new BpmFixTracker { ExpectsFix = true, ManifestItem = Item(lua) };
        Assert.False(fix.IsActive);
        Assert.Equal(expected, fix.Status().Status);
    }

    // ── The list of fixes ──

    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(50), Long = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task AskingAgainJoinsTheSlowRequestInsteadOfStartingOver()
    {
        int asked = 0;
        var answer = new TaskCompletionSource<DenuvoFixesResponse?>();
        var lookup = new DenuvoFixLookup((_, _) => { Interlocked.Increment(ref asked); return answer.Task; });

        Assert.Equal((false, null), await lookup.GetAsync(220, Soon));
        var second = lookup.GetAsync(220, Long);
        var list = new DenuvoFixesResponse { Name = "Half-Life 2" };
        answer.SetResult(list);

        Assert.Equal((true, list), await second);
        Assert.Equal((true, list), await lookup.GetAsync(220, Soon)); // remembered
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task ARecentListStaysWhenTheServerStopsAnswering()
    {
        var time = new FakeClock();
        var list = new DenuvoFixesResponse();
        bool up = true;
        var lookup = new DenuvoFixLookup((_, _) =>
            up ? Task.FromResult<DenuvoFixesResponse?>(list) : throw new IOException("down"), time);
        Assert.True((await lookup.GetAsync(220, Long)).Ok);

        up = false;
        time.Now += TimeSpan.FromMinutes(3);
        Assert.Equal((true, list), await lookup.GetAsync(220, Long));
        time.Now += TimeSpan.FromMinutes(20);
        Assert.Equal((false, null), await lookup.GetAsync(220, Long));

        up = true; // and it asks again soon
        time.Now += TimeSpan.FromSeconds(20);
        Assert.Equal((true, list), await lookup.GetAsync(220, Long));
    }

    [Fact]
    public async Task NoFixesIsAnAnswer()
    {
        var lookup = new DenuvoFixLookup((_, _) => Task.FromResult<DenuvoFixesResponse?>(null));
        Assert.Equal((true, null), await lookup.GetAsync(220, Long));
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddYears(50);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // ── Removing ──

    [Fact]
    public void RemovingAGameTakesItsSwitchedOffCopyAndNothingElse()
    {
        using var dir = new TempDir();
        foreach (string name in new[] { "220.lua", "220.lua.disabled", "2200.lua", "Steamtools.lua" })
            File.WriteAllText(Path.Combine(dir.Path, name), "x");

        Assert.Equal(2, LuaInstaller.DeleteLuas(dir.Path, 220).Count);
        Assert.Equal(["2200.lua", "Steamtools.lua"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order());
        Assert.Empty(LuaInstaller.DeleteLuas(dir.Path, 220));
        Assert.Empty(LuaInstaller.DeleteLuas(Path.Combine(dir.Path, "missing"), 220));
    }

    [Fact]
    public void TheNewProcessKnowsWhichUpdateWasTried()
    {
        Assert.Equal("1.2.9", UpdateService.Tried(["app.exe", "--minimized", UpdateService.TriedArg, "1.2.9"]));
        Assert.Null(UpdateService.Tried(["app.exe", UpdateService.TriedArg]));
        Assert.Null(UpdateService.Tried(["app.exe"]));
    }
}
