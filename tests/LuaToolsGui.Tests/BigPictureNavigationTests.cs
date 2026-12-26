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
