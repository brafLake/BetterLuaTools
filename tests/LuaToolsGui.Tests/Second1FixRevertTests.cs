using System.IO;
using System.IO.Compression;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second1FixRevertTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-second1-fix-").FullName;
    private string Game => Path.Combine(_root, "steamapps", "common", "TestGame");

    private ManifestJobFactory Factory()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(_root, "steamapps", "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _root);
        return new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
    }

    private JobResult Apply(ManifestJobFactory factory, params (string Name, string Text)[] files) =>
        ApplyAs(factory, "test", files);

    private JobResult ApplyAs(ManifestJobFactory factory, string id, params (string Name, string Text)[] files)
    {
        string zipPath = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            foreach (var (name, text) in files)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                    writer.Write(text);
        var apply = typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (JobResult)apply.Invoke(factory,
            [new DownloadedFile(zipPath, "fix.zip"), 42L, id, "TestGame", CancellationToken.None])!;
    }

    [Fact]
    public void AGameUpdateDoesNotLeaveTwoFixesWaitingForEachOther()
    {
        var factory = Factory();
        string dll = Path.Combine(Game, "game.dll");
        File.WriteAllText(dll, "original");
        Assert.True(Apply(factory, ("game.dll", "first")).Ok);
        Assert.True(ApplyAs(factory, "second", ("game.dll", "second")).Ok);
        File.WriteAllText(dll, "version 2"); // Steam updates the game

        Assert.True(factory.RevertDenuvoFix(42, "second", "TestGame").Ok);
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);

        Assert.Equal("version 2", File.ReadAllText(dll));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
