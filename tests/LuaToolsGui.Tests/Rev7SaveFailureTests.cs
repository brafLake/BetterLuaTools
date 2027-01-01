using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class Rev7SaveFailureTests
{
    [Fact]
    public void AReadOnlySettingsFileDoesNotThrowAndTheChangeIsSavedLater()
    {
        using var dir = new TempDir();
        string path = dir.File("settings.json");
        File.WriteAllText(path, """{"Language":"pt-BR"}""");
        var settings = new SettingsService(dir.Path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            settings.FastFetch = true;
            Assert.True(settings.FastFetch);
        }
        finally
        {
            foreach (string f in Directory.GetFiles(dir.Path)) File.SetAttributes(f, FileAttributes.Normal);
        }
        settings.ManagePageSize = 12;
        Assert.True(new SettingsService(dir.Path).FastFetch);
    }

    [Fact]
    public void AReadOnlyCacheFileDoesNotThrow()
    {
        using var dir = new TempDir();
        string path = dir.File("cache.json");
        File.WriteAllText(path, "{}");
        var cache = new CacheService(dir.Path);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            cache.OnboardingComplete = true;
            Assert.True(cache.OnboardingComplete);
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }
}
