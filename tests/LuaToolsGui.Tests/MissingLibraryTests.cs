using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public class MissingLibraryTests
{
    [Fact]
    public async Task LosingThePluginFolderClearsOpenDetailsAndBulkSelection()
    {
        using var dir = new TempDir();
        var settings = new SettingsService(dir.Path) { SteamPathOverride = dir.Path };
        var view = new ManageViewModel(new SteamService(settings), null!, null!, null!,
            new ToastService(), settings, null!, null!)
        {
            SelectedTile = new LuaTileViewModel(42, dir.File("42.lua"), DateTime.Now, "Test", false),
            SelectedCount = 1
        };

        await view.LoadAsync();

        Assert.False(view.IsDetailOpen);
        Assert.False(view.IsSelecting);
    }
}
