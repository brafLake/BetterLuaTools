using System.IO;
using System.IO.Compression;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Rev4FixBackupTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-rev4-fix-").FullName;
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
    public void AFileThatWasLockedThenUpdatedComesBackAsUpdatedAfterTheRetry()
    {
        var factory = Factory();
        string locked = Path.Combine(Game, "game.dll"), other = Path.Combine(Game, "other.dll");
        File.WriteAllText(locked, "version 1");
        File.WriteAllText(other, "other");

        // What a running game does: the file can be read, not replaced.
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(Apply(factory, ("game.dll", "fixed"), ("other.dll", "fixed")).Ok);

        File.WriteAllText(locked, "version 2"); // the game is updated
        Assert.True(Apply(factory, ("game.dll", "fixed"), ("other.dll", "fixed")).Ok);
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);

        Assert.Equal("version 2", File.ReadAllText(locked));
        Assert.Equal("other", File.ReadAllText(other));
    }

    [Fact]
    public void ABackupLeftBehindByARevertedFixDoesNotStandForAnUpdatedFile()
    {
        var factory = Factory();
        string dll = Path.Combine(Game, "game.dll"), backup = Path.Combine(Game, ".luatools-fix", "test", "game.dll.bak");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllText(backup, "version 1");
        File.WriteAllText(dll, "version 2");

        Assert.True(Apply(factory, ("game.dll", "fixed")).Ok);
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);

        Assert.Equal("version 2", File.ReadAllText(dll));
    }

    [Fact]
    public void ARevertWhoseRecordIsHeldCanBeFinishedLater()
    {
        var factory = Factory();
        string dll = Path.Combine(Game, "game.dll");
        File.WriteAllText(dll, "original");
        Assert.True(Apply(factory, ("game.dll", "fixed")).Ok);
        string record = Path.Combine(Game, ".luatools-fix", "test.json");

        using (File.Open(record, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);

        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.False(File.Exists(record));
        Assert.Equal("original", File.ReadAllText(dll));
    }

    [Fact]
    public void ARevertThatCannotReadItsBackupLeavesTheGameFileAlone()
    {
        var factory = Factory();
        string dll = Path.Combine(Game, "game.dll");
        File.WriteAllText(dll, new string('o', 4 << 20));
        Assert.True(Apply(factory, ("game.dll", "fixed")).Ok);
        string backup = Path.Combine(Game, ".luatools-fix", "test", "game.dll.bak");

        // The copy dies halfway, as with a bad sector.
        using (var held = new FileStream(backup, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            held.Lock(2 << 20, 1 << 20);
            Assert.False(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        }

        Assert.True(File.Exists(dll));
        Assert.Equal("fixed", File.ReadAllText(dll));
        Assert.Empty(Directory.EnumerateFiles(Game, "*.tmp", SearchOption.AllDirectories));
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.Equal(new string('o', 4 << 20), File.ReadAllText(dll));
    }

    [Fact]
    public void AGameUpdateDoesNotLeaveTheFixImpossibleToRevert()
    {
        var factory = Factory();
        string updated = Path.Combine(Game, "game.exe"), other = Path.Combine(Game, "api.dll"), added = Path.Combine(Game, "added.ini");
        File.WriteAllText(updated, "version 1");
        File.WriteAllText(other, "original");
        Assert.True(Apply(factory, ("game.exe", "fixed"), ("api.dll", "fixed"), ("added.ini", "fixed")).Ok);
        File.WriteAllText(updated, "version 2"); // Steam updates the game
        File.WriteAllText(added, "mine"); // and the person edits a file

        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);

        Assert.Equal("version 2", File.ReadAllText(updated));
        Assert.Equal("original", File.ReadAllText(other));
        Assert.Equal("mine", File.ReadAllText(added));
        Assert.False(File.Exists(ManifestJobFactory.GetFixRecordPath(Game, "test")));
    }

    [Fact]
    public void AFixUnderAnotherOneStillWaitsForThatOne()
    {
        var factory = Factory();
        string dll = Path.Combine(Game, "game.dll");
        File.WriteAllText(dll, "original");
        Assert.True(Apply(factory, ("game.dll", "first")).Ok);
        Assert.True(ApplyAs(factory, "second", ("game.dll", "second")).Ok);

        Assert.False(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.Equal("second", File.ReadAllText(dll));

        Assert.True(factory.RevertDenuvoFix(42, "second", "TestGame").Ok);
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.Equal("original", File.ReadAllText(dll));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
