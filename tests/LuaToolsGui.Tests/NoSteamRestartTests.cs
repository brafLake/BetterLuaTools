using System.IO;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public class NoSteamRestartTests
{
    private static readonly DateTime Start = new(2026, 12, 26, 10, 15, 13);

    [Fact]
    public void ASteamThatWasOpenBeforeTheUpdateIsNotRestarted()
    {
        Assert.False(BetterLuaToolsBootstrap.OpenedAfter(Start, [Start.AddMinutes(-10)]));
        Assert.False(BetterLuaToolsBootstrap.OpenedAfter(Start, [Start.AddMinutes(-10), Start.AddSeconds(4)]));
    }

    [Fact]
    public void ASteamOpenedLaterGetsTheNewDll() =>
        Assert.True(BetterLuaToolsBootstrap.OpenedAfter(Start, [Start.AddMinutes(30)]));

    [Fact]
    public void AnUpdateOnlyTouchesASteamThatIsJustOpening()
    {
        Assert.False(BetterLuaToolsBootstrap.InUse(Start, []));
        Assert.False(BetterLuaToolsBootstrap.InUse(Start, [Start.AddSeconds(-20)]));
        Assert.True(BetterLuaToolsBootstrap.InUse(Start, [Start.AddMinutes(-7)]));
    }

    [Fact]
    public void HomeCountsTheGamesWithoutTheirNames()
    {
        using var dir = new TempDir();
        foreach (string name in new[] { "570.lua", "730.lua", "620.lua.disabled", "notes.lua" })
            File.WriteAllText(dir.File(name), "");
        Assert.Equal(2, HomeViewModel.CountGames(dir.Path));
    }
}
