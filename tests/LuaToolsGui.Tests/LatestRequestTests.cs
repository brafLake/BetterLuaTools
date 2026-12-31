using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class LatestRequestTests
{
    [Fact]
    public void ANewerRequestSupersedesTheOneBefore()
    {
        var latest = new LatestRequest();
        var search = latest.Begin();
        Assert.True(latest.IsCurrent(search));

        var details = latest.Begin();
        Assert.True(search.IsCancellationRequested);
        Assert.False(latest.IsCurrent(search)); // its late answer, or its error, must not be shown
        Assert.True(latest.IsCurrent(details));
        Assert.False(details.IsCancellationRequested);
    }

    [Fact]
    public void CancelLeavesNothingCurrent()
    {
        var latest = new LatestRequest();
        var token = latest.Begin();
        latest.Cancel();
        Assert.True(token.IsCancellationRequested);
        Assert.False(latest.IsCurrent(token));
        Assert.False(latest.IsCurrent(default));
        latest.Cancel(); // harmless when idle
    }
}
