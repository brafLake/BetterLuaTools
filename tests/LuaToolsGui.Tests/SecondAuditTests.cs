using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SecondAuditTests
{
    [Theory]
    [InlineData("https://store.steampowered.com/app/220/\nhttps://steamdb.info/app/730/", 220L)]
    [InlineData("https://steamdb.info/app/730/\nhttps://store.steampowered.com/app/220/", 730L)]
    [InlineData("https://steamdb.info/app/0/ https://steamdb.info/app/220/", 220L)]
    [InlineData("steam://run/440 https://steamcommunity.com/app/10", 440L)]
    [InlineData("https://steamdb.info/app/0/", null)]
    public void FirstValidLinkInReadingOrderWins(string text, long? expected) =>
        Assert.Equal(expected, SteamLinkParser.AppIdFrom(text));

    [Fact]
    public void NullListsInTheCacheComeBackEmptyAndKeepTheRest()
    {
        var data = CacheService.Parse("""{"DownloadHistory":null,"LoadedAppIds":null,"OnboardingComplete":true,"DonatedAppIds":["7"]}""");
        Assert.Empty(data.DownloadHistory);
        Assert.Empty(data.LoadedAppIds);
        Assert.True(data.OnboardingComplete);
        Assert.Equal("7", Assert.Single(data.DonatedAppIds));
    }
}
