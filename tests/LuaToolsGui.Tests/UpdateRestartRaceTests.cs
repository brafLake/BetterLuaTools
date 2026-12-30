using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class UpdateRestartRaceTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Does_not_restart_if_state_changes_before_dispatch(bool window, bool busy, bool game)
    {
        var state = new AppUpdateWatcher.Situation(false, false, false);
        bool restarted = false;

        bool result = AppUpdateWatcher.TryRestartIfIdle(
            () => state,
            work =>
            {
                // A user action or a game can start while the UI dispatch is pending.
                state = new(window, busy, game);
                return work();
            },
            () => restarted = true);

        Assert.False(result);
        Assert.False(restarted);
    }

    [Fact]
    public void Restarts_when_still_idle_on_the_dispatcher()
    {
        bool restarted = false;
        bool result = AppUpdateWatcher.TryRestartIfIdle(
            () => new(false, false, false),
            work => work(),
            () => restarted = true);

        Assert.True(result);
        Assert.True(restarted);
    }
}
