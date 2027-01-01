using LuaToolsGui.Services;
using Xunit;
using Look = LuaToolsGui.Services.SteamCloser.Look;
using State = LuaToolsGui.Services.SteamServiceState;

namespace LuaToolsGui.Tests;

public sealed class SteamCloserTests
{
    private readonly List<string> _did = [];
    private TimeSpan _clock;

    private static readonly Look Closed = new(false, TimeSpan.Zero, false, State.Stopped, false);
    private static Look Open(double seconds, bool pages = true, State service = State.Running, bool game = false) =>
        new(true, TimeSpan.FromSeconds(seconds), pages, service, game);

    private void Close(Func<double, Look> steam) => new SteamCloser(
        () => steam(_clock.TotalSeconds),
        () => _did.Add(FormattableString.Invariant($"ask {_clock.TotalSeconds}")),
        () => _did.Add(FormattableString.Invariant($"kill {_clock.TotalSeconds}")),
        t => _clock += t).Close();

    private bool Asked => _did.Any(d => d.StartsWith("ask"));

    [Fact]
    public void ASteamInUseIsAskedAtOnceAndNotKilled()
    {
        Close(t => Asked && t >= 6 ? Closed : Open(3600 + t));
        Assert.Equal(["ask 0"], _did);
    }

    [Fact]
    public void ASteamThatIsUpdatingItsServiceIsLeftToFinish()
    {
        // The service starts, replaces its own files, and starts again.
        Close(t => Asked ? Closed : Open(t, pages: t > 3, service: t < 5 ? State.Running : t < 9 ? State.StartPending : State.Running));
        Assert.Equal(["ask 11.5"], _did);
    }

    [Fact]
    public void ASteamThatDoesNotAnswerIsKilled()
    {
        Close(t => _did.Count == 2 ? Closed : Open(3600 + t));
        Assert.Equal(["ask 0", "kill 20"], _did);
    }

    [Fact]
    public void WaitingForTheServiceHasALimit()
    {
        Close(t => Asked ? Closed : Open(t, service: State.Stopped));
        Assert.Equal(["ask 60"], _did);
    }

    [Fact]
    public void WithAGameOpenItClosesAsThePersonWasTold()
    {
        Close(t => _did.Count > 0 ? Closed : Open(3600, game: true));
        Assert.Equal(["kill 0"], _did);
    }

    [Fact]
    public void ReturnsOnlyWhenTheOldServiceIsGone()
    {
        Close(t => !Asked ? Open(3600 + t) : Closed with { Service = t < 5 ? State.StopPending : State.Stopped });
        Assert.Equal(TimeSpan.FromSeconds(5), _clock);
    }

    [Fact]
    public void NothingIsDoneWhenSteamIsClosed()
    {
        Close(_ => Closed);
        Assert.Empty(_did);
        Assert.Equal(TimeSpan.Zero, _clock);
    }

    [Fact]
    public void TheRealServiceStateCanBeRead() => Assert.True(Enum.IsDefined(SteamCloser.ServiceState()));
}
