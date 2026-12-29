using System.IO;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.AppInfo;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class LaunchRestoreFailureTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-launch-").FullName;

    [Fact]
    public async Task AFailedRestoreKeepsTheOriginalLaunchOptions()
    {
        var store = new LaunchModStore(Path.Combine(_root, "mods.json"));
        // No appinfo.vdf: the write fails.
        var service = new LaunchOptionsService(() => null, () => false, () => { }, () => { }, store, null);
        service.Stage(42, 1, [new LaunchOption { Executable = "original.exe" }], [new LaunchOption { Executable = "mine.exe" }]);
        var vm = new LaunchOptionsViewModel(service, new ToastService()) { AppId = 42, Confirm = (_, _) => true };

        await vm.RestoreCommand.ExecuteAsync(null);

        Assert.Equal("original.exe", Assert.Single(store.Get(42)!.Original).Executable);
    }

    [Fact]
    public void ATornStoreKeepsTheOriginalsFromItsBackup()
    {
        string path = Path.Combine(_root, "mods.json");
        var store = new LaunchModStore(path);
        store.Save(42, 1, [new LaunchOption { Executable = "original.exe" }], [new LaunchOption { Executable = "a.exe" }]);
        store.Save(42, 1, [new LaunchOption { Executable = "a.exe" }], [new LaunchOption { Executable = "b.exe" }]);
        File.WriteAllText(path, "[ {");

        Assert.Equal("original.exe", Assert.Single(new LaunchModStore(path).Get(42)!.Original).Executable);
        // And again on the start after that, with nothing saved in between.
        Assert.Equal("original.exe", Assert.Single(new LaunchModStore(path).Get(42)!.Original).Executable);
    }

    [Fact]
    public void ARestoredEditStaysForgotten()
    {
        string path = Path.Combine(_root, "mods.json");
        var store = new LaunchModStore(path);
        store.Save(42, 1, [new LaunchOption { Executable = "original.exe" }], [new LaunchOption { Executable = "mine.exe" }]);
        store.Save(42, 1, [new LaunchOption { Executable = "original.exe" }], [new LaunchOption { Executable = "mine.exe" }]);
        store.Remove(42);

        Assert.Null(new LaunchModStore(path).Get(42));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
