using System.IO;
using System.Text.Json;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SettingsReadFailureTests
{
    [Fact]
    public void AFileLockedDuringStartupKeepsExistingSettingsWhenSavedLater()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        File.WriteAllText(path, """{"FastFetch":true,"Language":"pt-BR","FutureField":42}""");

        SettingsService settings;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            settings = new SettingsService(dir.Path);

        settings.ManagePageSize = 12;
        var reloaded = new SettingsService(dir.Path);
        Assert.True(reloaded.FastFetch);
        Assert.Equal("pt-BR", reloaded.Language);
        Assert.Equal(12, reloaded.ManagePageSize);
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(json.RootElement.TryGetProperty("FutureField", out _));
    }

    [Fact]
    public void ChangesMadeWhileTheFileIsLockedAreReconciledAfterUnlock()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        File.WriteAllText(path, """{"FastFetch":true,"Language":"pt-BR"}""");

        SettingsService settings;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            settings = new SettingsService(dir.Path);
            settings.FastFetch = false;
            Assert.False(settings.FastFetch);
            Assert.Equal(locked.Length, new FileInfo(path).Length);
        }

        settings.ManagePageSize = 12;
        var reloaded = new SettingsService(dir.Path);
        Assert.False(reloaded.FastFetch);
        Assert.Equal("pt-BR", reloaded.Language);
        Assert.Equal(12, reloaded.ManagePageSize);
    }

    [Fact]
    public void InvalidPrimaryIsPreservedAndTheBackupIsUsed()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        File.WriteAllText(path, "{");
        File.WriteAllText(dir.File("settings.json.bak"), """{"Language":"pt-BR"}""");

        var settings = new SettingsService(dir.Path);
        Assert.Equal("pt-BR", settings.Language);
        settings.FastFetch = true;
        Assert.True(new SettingsService(dir.Path).FastFetch);
        Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt.*"));
    }
}
