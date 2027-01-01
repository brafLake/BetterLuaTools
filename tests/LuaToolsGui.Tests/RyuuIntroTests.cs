using System.IO;
using System.Runtime.CompilerServices;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>The introduction of the second source shows on Home until it is answered, and only once.</summary>
public sealed class RyuuIntroTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-ryuu-intro-").FullName;
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    private static HomeViewModel Home(SettingsService settings)
    {
        // Only the settings matter here; the other services want a whole running program.
        var home = (HomeViewModel)RuntimeHelpers.GetUninitializedObject(typeof(HomeViewModel));
        typeof(HomeViewModel).GetField("_settings", System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.NonPublic)!.SetValue(home, settings);
        return home;
    }

    [Fact]
    public void ItGoesAwayForGoodOnceAnswered()
    {
        var home = Home(new SettingsService(_root));
        var changed = new List<string?>();
        home.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(home.ShowRyuuIntro);

        home.CloseRyuuIntroCommand.Execute(null);

        Assert.False(home.ShowRyuuIntro);
        Assert.Contains(nameof(HomeViewModel.ShowRyuuIntro), changed);
        Assert.False(Home(new SettingsService(_root)).ShowRyuuIntro);
    }

    [Fact]
    public void OpeningTheSettingsAnswersIt()
    {
        var home = Home(new SettingsService(_root));
        bool opened = false;
        home.NavigateToSettings = () => opened = true;

        home.OpenRyuuSettingsCommand.Execute(null);

        Assert.True(opened);
        Assert.False(home.ShowRyuuIntro);
    }

    [Fact]
    public void WhoAlreadyHasAKeyDoesNotSeeIt() =>
        Assert.False(Home(new SettingsService(_root) { RyuuAuthKey = "test" }).ShowRyuuIntro);
}
