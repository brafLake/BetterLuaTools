using System.IO;
using System.Runtime.CompilerServices;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class UnlistedFixDesktopTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-unlisted-").FullName;

    [Fact]
    public async Task TheFixesPageCanRevertAFixNoSourceListsAnyMore()
    {
        string apps = Path.Combine(_root, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_220.acf"), "\"appid\" \"220\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");
        string record = ManifestJobFactory.GetFixRecordPath(game, "ryuu:fix.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, """{"appId":220,"fixId":"ryuu:fix.zip","files":[{"action":"added","relativePath":"a.dll"}]}""");

        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root, RyuuMode = "off" };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _root);
        // Offline and Ryuu off: neither source answers.
        var api = (LuaToolsApiClient)RuntimeHelpers.GetUninitializedObject(typeof(LuaToolsApiClient));
        var page = new FixesViewModel(api, null!, null!, new ToastService(), settings, null!, null!, library, steam, index);

        await page.OpenForAppIdAsync(220);

        var fix = Assert.Single(page.Fixes);
        Assert.Equal("ryuu:fix.zip", fix.Id);
        Assert.True(fix.IsApplied);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}

public sealed class OldLuaOnlyMarkerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-marker-").FullName;

    [Fact]
    public void AnOldMarkerStopsCountingOnceTheGameLuaIsGone()
    {
        // Written by a version that did not note which lua the fix installed.
        string marker = Path.Combine(_root, "fixstate", "220", "f1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, """{"appId":220,"fixId":"f1"}""");
        string luaDir = Path.Combine(_root, "stplug-in");
        Directory.CreateDirectory(luaDir);
        var fix = new LuaToolsGui.Models.DenuvoFix { Id = "f1", HasManifest = true };

        Assert.False(ManifestJobFactory.IsFixApplied(220, null, fix, _root, luaDir));

        File.WriteAllText(Path.Combine(luaDir, "220.lua"), "addappid(220)");
        Assert.True(ManifestJobFactory.IsFixApplied(220, null, fix, _root, luaDir)); // cannot be told apart
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
