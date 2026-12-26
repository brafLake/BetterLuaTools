using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SettingsServiceTests
{
    private const string Key = "test-key-1234567890";

    private static string AllText(TempDir dir) =>
        string.Join("\n", Directory.GetFiles(dir.Path).Select(File.ReadAllText));

    [Fact]
    public void TheRyuuKeyIsNotReadableOnDisk()
    {
        using var dir = new TempDir();
        var settings = new SettingsService(dir.Path) { RyuuAuthKey = $"  {Key} " };
        Assert.Equal(Key, settings.RyuuAuthKey);
        settings.FastFetch = true; // a second save, so there is a .bak as well
        Assert.DoesNotContain(Key, AllText(dir));
        Assert.Equal(Key, new SettingsService(dir.Path).RyuuAuthKey);
    }

    [Fact]
    public void AKeyFromAnOlderVersionIsKeptAndEncryptedEverywhere()
    {
        using var dir = new TempDir();
        string old = $$"""{"RyuuAuthKey":"{{Key}}","HubcapApiKey":"smm_x","FromTheFuture":7}""";
        File.WriteAllText(dir.File("settings.json"), old);
        File.WriteAllText(dir.File("settings.json.bak"), old);

        var settings = new SettingsService(dir.Path);
        Assert.Equal(Key, settings.RyuuAuthKey);
        Assert.DoesNotContain(Key, AllText(dir));

        var again = new SettingsService(dir.Path);
        Assert.Equal(Key, again.RyuuAuthKey);
        Assert.Equal("smm_x", again.HubcapApiKey);
        Assert.Contains("FromTheFuture", File.ReadAllText(dir.File("settings.json")));
    }

    [Fact]
    public void AKeyThisAccountCannotReadCountsAsNotSet()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("settings.json"), """{"RyuuAuthKeyProtected":"AAAA","FastFetch":true}""");
        var settings = new SettingsService(dir.Path);
        Assert.Null(settings.RyuuAuthKey);
        Assert.True(settings.FastFetch);
    }

    [Fact]
    public void ClearingTheKeyRemovesIt()
    {
        using var dir = new TempDir();
        var settings = new SettingsService(dir.Path) { RyuuAuthKey = Key };
        settings.RyuuAuthKey = "";
        Assert.Null(settings.RyuuAuthKey);
        Assert.Null(new SettingsService(dir.Path).RyuuAuthKey);
        Assert.False(File.Exists(dir.File("settings.json"))); // nothing left worth keeping
    }
}
