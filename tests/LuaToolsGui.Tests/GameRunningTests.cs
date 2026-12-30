using System.IO;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.AppInfo;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class GameRunningTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-running-").FullName;

    [Fact]
    public void LaunchOptionsAreNotWrittenWhileSteamMayNotBeClosed()
    {
        string appInfo = Path.Combine(_root, "appinfo.vdf");
        File.WriteAllText(appInfo, "untouched");
        bool started = false;
        var service = new LaunchOptionsService(() => appInfo, () => true,
            () => SteamService.RefuseWhileAGameRuns(true), () => started = true,
            new LaunchModStore(Path.Combine(_root, "mods.json")), _root);

        var result = service.Apply(new Dictionary<int, IReadOnlyList<LaunchOption>> { [42] = [new LaunchOption()] }, true);

        Assert.False(result.Ok);
        Assert.Equal(LuaToolsGui.Resources.Strings.Steam_GameRunning, result.Error);
        Assert.Equal("untouched", File.ReadAllText(appInfo));
        Assert.False(started);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

public sealed class OnboardingWithAGameOpenTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-welcome-").FullName;

    [Fact]
    public void TheWelcomeChoicesWaitForTheGameToBeClosed()
    {
        var cache = new CacheService(_root);
        var auth = new AuthService(Path.Combine(_root, "auth.dat"), new System.Net.Http.HttpClientHandler());
        var welcome = new LuaToolsGui.ViewModels.OnboardingViewModel(auth, cache, null!, null!, null!, null!, new ToastService())
            { IsOpen = true, SteamCannotBeClosed = () => true };

        welcome.FinishCommand.Execute(null);

        Assert.True(welcome.IsOpen);
        Assert.False(cache.OnboardingComplete);
    }

    [Fact]
    public async Task TheSteamDllIsNotForgottenWhenNothingIsChosen()
    {
        var auth = new AuthService(Path.Combine(_root, "auth.dat"), new System.Net.Http.HttpClientHandler());
        var patched = new TaskCompletionSource();
        var welcome = new LuaToolsGui.ViewModels.OnboardingViewModel(auth, new CacheService(_root), null!, null!, null!, null!, new ToastService())
            { IsOpen = true, ApplyRecommended = false, InstallPlugin = false, FinishSteamPatch = patched.SetResult };

        welcome.FinishCommand.Execute(null);

        await patched.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(welcome.IsOpen);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
