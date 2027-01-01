using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class BigPictureNavigationTests
{
    [Theory]
    [InlineData(null, 0u)]
    [InlineData("", 0u)]
    [InlineData("{}", 0u)]
    [InlineData("{\"appid\":0}", 0u)]
    [InlineData("{\"appid\":4001890}", 4001890u)]
    [InlineData("{\"appid\":\"4001890\"}", 4001890u)]
    [InlineData("{\"appid\":4294967295}", uint.MaxValue)]
    public void AcceptsOptionalValidAppId(string? body, uint expected)
    {
        Assert.True(BigPictureRestartRequest.TryParseAppId(body, out var appId));
        Assert.Equal(expected, appId);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"appid\":null}")]
    [InlineData("{\"appid\":-1}")]
    [InlineData("{\"appid\":4294967296}")]
    [InlineData("{\"appid\":1.5}")]
    [InlineData("{\"appid\":\"abc\"}")]
    public void RejectsInvalidRequests(string body) =>
        Assert.False(BigPictureRestartRequest.TryParseAppId(body, out _));

    [Fact]
    public void RetriesAreThrottledAndExpire()
    {
        var navigation = new BigPictureNavigation();
        navigation.Request(4001890, 100);
        Assert.True(navigation.TryBeginCheck(100, out var appId, out var version));
        Assert.Equal(4001890, appId);
        Assert.True(navigation.TryMarkSent(version, 100));
        Assert.False(navigation.TryBeginCheck(2099, out _, out _));
        Assert.True(navigation.TryBeginCheck(2100, out _, out _));
        Assert.False(navigation.TryMarkSent(version, 10099));
        Assert.True(navigation.TryMarkSent(version, 10100));
        Assert.False(navigation.TryBeginCheck(180100, out _, out _));
    }

    [Fact]
    public void OlderCompletionCannotClearAReplacementRequest()
    {
        var navigation = new BigPictureNavigation();
        navigation.Request(42, 100);
        Assert.True(navigation.TryBeginCheck(100, out _, out var oldVersion));
        navigation.Request(42, 101);
        navigation.Complete(oldVersion);
        Assert.False(navigation.TryMarkSent(oldVersion, 101));
        Assert.True(navigation.TryBeginCheck(101, out var appId, out var version));
        Assert.Equal(42, appId);
        navigation.Complete(version);
        Assert.False(navigation.TryBeginCheck(5000, out _, out _));
    }

    private static BigPictureNavigation OpenNow(out long version)
    {
        var navigation = new BigPictureNavigation();
        navigation.Request(42, 0, checkIntervalMs: 600, retryIntervalMs: 1200, timeoutMs: 45_000);
        Assert.True(navigation.TryBeginCheck(0, out _, out version));
        return navigation;
    }

    [Fact]
    public void SendsOnceWhileThePageIsOpening()
    {
        var navigation = OpenNow(out var version);
        Assert.Equal(NavigationStep.Send, navigation.Next(version, 0, true, false, false));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 2000, true, true, false));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 6000, true, true, false));
        Assert.Equal(NavigationStep.Done, navigation.Next(version, 7000, true, true, true));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 9000, true, false, false));
    }

    [Fact]
    public void RetriesWhenSteamIgnoredTheCommandOrThePageNeverRendered()
    {
        var navigation = OpenNow(out var version);
        Assert.Equal(NavigationStep.Send, navigation.Next(version, 0, true, false, false));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 1100, true, false, false));
        Assert.Equal(NavigationStep.Send, navigation.Next(version, 1200, true, false, false));
        // Eight seconds from the arrival, not from the command, however late the arrival was seen.
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 9100, true, true, false));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 17_000, true, true, false));
        Assert.Equal(NavigationStep.Send, navigation.Next(version, 17_100, true, true, false));
    }

    [Fact]
    public void NeverDragsTheUserBackAfterTheyLeaveThePage()
    {
        var navigation = OpenNow(out var version);
        Assert.Equal(NavigationStep.Send, navigation.Next(version, 0, true, false, false));
        Assert.Equal(NavigationStep.Wait, navigation.Next(version, 1500, true, true, false));
        Assert.Equal(NavigationStep.Done, navigation.Next(version, 3000, true, false, false));
        Assert.False(navigation.TryBeginCheck(4000, out _, out _));
    }

    [Fact]
    public void SendsNothingWhileBigPictureIsNotOpen()
    {
        var navigation = OpenNow(out var version);
        for (long t = 0; t < 45_000; t += 2000)
            Assert.Equal(NavigationStep.Wait, navigation.Next(version, t, false, false, false));
    }

    [Theory]
    [InlineData("https://steamloopback.host/routes/library/app/42", true)]
    [InlineData("https://steamloopback.host/routes/library/app/42/achievements", true)]
    [InlineData("https://steamloopback.host/routes/library/app/420", false)]
    [InlineData("https://steamloopback.host/routes/library/app/42abc", false)]
    [InlineData("https://steamloopback.host/routes/library/home?next=/library/app/42", false)]
    [InlineData("https://steamloopback.host/routes/library/home", false)]
    [InlineData(null, false)]
    public void RecognisesTheAppRoute(string? url, bool expected) =>
        Assert.Equal(expected, BigPictureNavigation.IsAppRoute(url, 42));

    [Fact]
    public void ClearingCancelsPendingNavigation()
    {
        var navigation = new BigPictureNavigation();
        navigation.Request(42, 100);
        Assert.True(navigation.TryBeginCheck(100, out _, out var version));
        navigation.Clear();
        Assert.False(navigation.TryMarkSent(version, 100));
        Assert.False(navigation.TryBeginCheck(5000, out _, out _));
    }
}
