using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class AppUpdateWatcherTests
{
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void Restarts_only_when_nobody_would_notice(bool window, bool busy, bool game, bool expected) =>
        Assert.Equal(expected, new AppUpdateWatcher.Situation(window, busy, game).CanRestart);

    /// <summary>A merge that brings upstream's address back would replace this app with the original one.</summary>
    [Fact]
    public void Updates_come_only_from_our_own_releases() =>
        Assert.Equal(["https://github.com/brafLake/BetterLuaTools"], AppConfig.GithubReleasesRepos);

    [Fact]
    public void Dll_of_our_previous_version_still_counts_as_ours()
    {
        string steam = Directory.CreateTempSubdirectory("btl-steam-").FullName;
        try
        {
            string dll = Path.Combine(steam, "OpenSteamTool.dll");
            File.WriteAllText(dll, "MZ.. v1.1.1-btl ..");
            Assert.True(BetterLuaToolsBootstrap.IsPatchedBstInstalled(steam));
            File.WriteAllText(dll, "MZ.. v1.1.1 ..");
            Assert.False(BetterLuaToolsBootstrap.IsPatchedBstInstalled(steam));
        }
        finally { Directory.Delete(steam, recursive: true); }
    }
}
