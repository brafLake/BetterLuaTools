using System.IO;
using System.Runtime.CompilerServices;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second7MoreScreenTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-second7-").FullName;

    [Fact]
    public async Task TheFixFiltersAppearWhenARefreshSucceedsAfterAFailedLoad()
    {
        string apps = Path.Combine(_root, "steamapps");
        string game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_220.acf"), "\"appid\" \"220\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");

        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root, RyuuMode = "off" };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _root);
        // Offline and Ryuu off: nothing to list until a fix is recorded in the game folder.
        var api = (LuaToolsApiClient)RuntimeHelpers.GetUninitializedObject(typeof(LuaToolsApiClient));
        var page = new FixesViewModel(api, null!, null!, new ToastService(), settings, null!, null!, library, steam, index);
        await page.LoadAsync();
        Assert.False(page.CanFilter);
        bool? shown = null;
        page.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FixesViewModel.CanFilter)) shown = page.CanFilter; };

        string record = ManifestJobFactory.GetFixRecordPath(game, "ryuu:fix.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, """{"appId":220,"fixId":"ryuu:fix.zip","files":[{"action":"added","relativePath":"a.dll"}]}""");
        await page.LoadAsync(force: true);

        Assert.True(shown);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
