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

    [Theory]
    [InlineData("about:blank?createflags=274&minwidth=1010&browserType=4&useragent=Valve%20Steam%20Client", true)]
    [InlineData("about:blank?createflags=274&browserType=4&useragent=Valve%20Steam%20Gamepad", false)]
    [InlineData("about:blank?createflags=4538634&pid=0&browser=-1&screenavailwidth=2048", false)]
    [InlineData("about:blank?createflags=274&browserType=41&useragent=Valve%20Steam%20Client", false)]
    [InlineData("https://store.steampowered.com/app/220/", false)]
    [InlineData(null, false)]
    public void OnlyTheDesktopMainWindowGetsTheLibraryButton(string? url, bool expected) =>
        Assert.Equal(expected, CefInjectorService.IsDesktopLibraryTarget(url));
}
