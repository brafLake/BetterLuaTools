using System.IO;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public class CacheServiceTests
{
    private static DownloadHistoryRecord Record(string id) => new(id, "Manifest", 220, "HL2", "x", 1, "Completed", null, 5);

    [Fact]
    public void NullEntriesInsideAListAreDropped()
    {
        var data = CacheService.Parse("""{"DownloadHistory":[null,{"Id":"a","Kind":"Dlc","AppId":1}],"DonatedAppIds":[null,"7"]}""");
        Assert.Equal("a", Assert.Single(data.DownloadHistory).Id);
        Assert.Equal("7", Assert.Single(data.DonatedAppIds));
    }

    [Fact]
    public void AFileInUseAtStartupIsNeverErasedAndIsPickedUpLater()
    {
        using var dir = new TempDir();
        new CacheService(dir.Path).SaveDownloadHistory([Record("old")]);

        CacheService cache;
        using (new FileStream(dir.File("cache.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            cache = new CacheService(dir.Path);
            Assert.Empty(cache.GetDownloadHistory());
            cache.AddLoadedAppId(440);                  // cannot be written yet
            cache.SaveDonatedAppIds(["7"]);
        }
        cache.OnboardingComplete = true;                // the file is free again

        var reloaded = new CacheService(dir.Path);
        Assert.Equal("old", Assert.Single(reloaded.GetDownloadHistory()).Id);
        Assert.Equal([440L], reloaded.GetLoadedAppIds());
        Assert.Equal(["7"], reloaded.GetDonatedAppIds());
        Assert.True(reloaded.OnboardingComplete);
    }

    [Fact]
    public void ABrokenFileIsSetAside()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("cache.json"), "{ not json");
        new CacheService(dir.Path).AddLoadedAppId(440);
        Assert.Equal("{ not json", File.ReadAllText(dir.File("cache.json.bad")));
        Assert.Equal([440L], new CacheService(dir.Path).GetLoadedAppIds());
    }

    [Fact]
    public void ABrokenFileThatCannotBeSetAsideIsLeftAlone()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("cache.json"), "{ not json");
        Directory.CreateDirectory(dir.File("cache.json.bad")); // the copy cannot be made
        new CacheService(dir.Path).AddLoadedAppId(440);
        Assert.Equal("{ not json", File.ReadAllText(dir.File("cache.json")));
    }

    [Fact]
    public void AClearedHistoryStaysCleared()
    {
        using var dir = new TempDir();
        var cache = new CacheService(dir.Path);
        cache.SaveDownloadHistory([Record("a")]);
        // Open in a way that refuses deleting but allows writing the replacement once released.
        using (var held = new FileStream(dir.File("cache.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // A thread of its own: on a busy machine the pool can take seconds to start a task.
            var release = new Thread(() => { Thread.Sleep(60); held.Dispose(); });
            release.Start();
            cache.SaveDownloadHistory([]);
            release.Join();
        }
        Assert.Empty(new CacheService(dir.Path).GetDownloadHistory());
    }

    /// <summary>A cache whose file was in use at startup and is free again, so the next save reads it.</summary>
    private static CacheService OpenedWhileInUse(TempDir dir, Action<CacheService>? meanwhile = null)
    {
        using var held = new FileStream(dir.File("cache.json"), FileMode.Open, FileAccess.Read, FileShare.None);
        var cache = new CacheService(dir.Path);
        meanwhile?.Invoke(cache);
        return cache;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHistoryClearedBeforeTheFileCouldBeReadStaysCleared(bool whileInUse)
    {
        using var dir = new TempDir();
        new CacheService(dir.Path).SaveDownloadHistory([Record("old")]);

        var cache = OpenedWhileInUse(dir, c =>
        {
            c.SaveDownloadHistory([Record("new")]);
            if (whileInUse) c.ClearDownloadHistory();
        });
        if (!whileInUse) cache.ClearDownloadHistory();
        cache.OnboardingComplete = true;

        Assert.Empty(new CacheService(dir.Path).GetDownloadHistory());
    }

    [Fact]
    public void AHistoryReadLateIsNotLostToTheNextDownloads()
    {
        using var dir = new TempDir();
        new CacheService(dir.Path).SaveDownloadHistory([Record("old")]);

        var cache = OpenedWhileInUse(dir);
        cache.SaveDownloadHistory([Record("a")]);
        cache.SaveDownloadHistory([Record("a"), Record("b")]); // the queue only knows its own
        cache.SaveDownloadHistory([Record("b")]);              // "a" removed by the user

        var ids = new CacheService(dir.Path).GetDownloadHistory().Select(r => r.Id).Order();
        Assert.Equal(["b", "old"], ids);
    }

    [Fact]
    public void AnEntryReadLateButShownCanBeRemoved()
    {
        using var dir = new TempDir();
        new CacheService(dir.Path).SaveDownloadHistory([Record("old"), Record("older")]);

        var cache = OpenedWhileInUse(dir);
        cache.OnboardingComplete = true;                       // read now
        Assert.Equal(2, cache.GetDownloadHistory().Count);     // and shown
        cache.SaveDownloadHistory([Record("old")]);

        Assert.Equal("old", Assert.Single(new CacheService(dir.Path).GetDownloadHistory()).Id);
    }

    [Fact]
    public void RecentGamesDismissedOrRemovedBeforeTheFileCouldBeReadStayGone()
    {
        using var dir = new TempDir();
        var before = new CacheService(dir.Path);
        before.AddLoadedAppId(440);
        before.AddLoadedAppId(570);

        OpenedWhileInUse(dir, c => c.RemoveLoadedAppId(440)).OnboardingComplete = true;
        Assert.Equal([570L], new CacheService(dir.Path).GetLoadedAppIds());

        OpenedWhileInUse(dir, c => { c.ClearLoadedAppIds(); c.AddLoadedAppId(730); }).OnboardingComplete = true;
        Assert.Equal([730L], new CacheService(dir.Path).GetLoadedAppIds());

        OpenedWhileInUse(dir, c => { c.RemoveLoadedAppId(730); c.AddLoadedAppId(730); }).OnboardingComplete = true;
        Assert.Equal([730L], new CacheService(dir.Path).GetLoadedAppIds());
    }

    [Fact]
    public void AValueTurnedOffBeforeTheFileCouldBeReadStaysOff()
    {
        using var dir = new TempDir();
        var before = new CacheService(dir.Path) { OstMigrationPending = true, SteamlessVersion = "v1" };
        before.AddLoadedAppId(440);

        OpenedWhileInUse(dir, c => c.OstMigrationPending = false).OnboardingComplete = true;

        var after = new CacheService(dir.Path);
        Assert.False(after.OstMigrationPending);
        Assert.Equal("v1", after.SteamlessVersion); // not touched, so kept
    }
}
