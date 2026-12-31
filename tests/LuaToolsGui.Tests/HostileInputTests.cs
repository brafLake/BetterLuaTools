using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Names and files that come from a server or an archive must not reach outside their place.</summary>
public sealed class HostileInputTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-hostile-").FullName;
    private string Common => Path.Combine(_root, "steamapps", "common");
    private string Game => Path.Combine(Common, "TestGame");
    private string Records => Path.Combine(Game, ".luatools-fix");
    private readonly SettingsService _settings;
    private readonly SteamLibraryService _library;
    private readonly LuaInstaller _installer;
    private readonly ManifestJobFactory _factory;

    public HostileInputTests()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(_root, "steam.exe"), "");
        InstallDir("TestGame");
        File.WriteAllText(Path.Combine(Game, "game.exe"), "game");
        _settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root };
        var steam = new SteamService(_settings);
        _library = new SteamLibraryService(steam);
        _installer = new LuaInstaller(steam, _settings, new CacheService(_root),
            new LuaVault(() => steam.StPlugInDir, Path.Combine(_root, "vault")));
        _factory = new ManifestJobFactory(null!, null!, _settings, _installer, _library, null!, new ToastService(), null!, null!,
            null!, new AppliedFixIndexService(_library, NullLogger<AppliedFixIndexService>.Instance, _root), null!);
    }

    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ } }

    private void InstallDir(string value) => File.WriteAllText(Path.Combine(_root, "steamapps", "appmanifest_42.acf"),
        $"\"AppState\"\n{{\n\"appid\" \"42\"\n\"installdir\" \"{value.Replace("\\", "\\\\")}\"\n}}");

    private string Zip(params (string Name, string Text)[] files)
    {
        string path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in files)
        {
            var entry = zip.CreateEntry(name);
            if (name.EndsWith('/')) continue;
            using var writer = new StreamWriter(entry.Open());
            writer.Write(text);
        }
        return path;
    }

    private JobResult Call(string method, params object?[] args) => (JobResult)typeof(ManifestJobFactory)
        .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_factory, args)!;

    private JobResult Apply(string id, params (string, string)[] files) =>
        Call("ApplyDenuvoFix", new DownloadedFile(Zip(files), "fix.zip"), 42L, id, "TestGame", CancellationToken.None);

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData(".. ")]
    public void AFixNamedLikeAFolderNeverDeletesTheGame(string id)
    {
        Assert.True(Apply("other", ("other.dll", "x")).Ok);

        Assert.False(Apply(id, ("folder/", "")).Ok); // nothing in it: what it left is cleaned up
        Assert.True(File.Exists(Path.Combine(Game, "game.exe")));

        Assert.True(Apply(id, ("mine.dll", "x")).Ok);
        Assert.True(_factory.RevertDenuvoFix(42, id, "TestGame").Ok);
        Assert.True(File.Exists(Path.Combine(Game, "game.exe")));
        Assert.True(File.Exists(Path.Combine(Records, "other.json")));
    }

    [Theory]
    [InlineData(".luatools-fix/evil.json")]
    [InlineData("./.luatools-fix/evil.json")]
    [InlineData("sub/../.luatools-fix/evil.json")]
    [InlineData(".\\.LuaTools-Fix\\evil.json")]
    public void AFixCannotWriteAmongTheRecords(string name)
    {
        Apply("good", (name, "{}"), ("ok.dll", "x"));

        Assert.True(File.Exists(Path.Combine(Game, "ok.dll")));
        Assert.False(File.Exists(Path.Combine(Records, "evil.json")));
    }

    [Theory]
    [InlineData(@"..\..\..\payload.zip", "payload.zip")]
    [InlineData("../../x.zip", "x.zip")]
    [InlineData("..", "fix.zip")]
    [InlineData(null, "fix.zip")]
    [InlineData("Game Fix.zip", "Game Fix.zip")]
    public void OnlyTheNameOfAFileIsUsed(string? name, string expected) =>
        Assert.Equal(expected, ManifestJobFactory.FileNameOnly(name));

    [Theory]
    [InlineData(@"..\..\settings")]
    [InlineData("..")]
    [InlineData("")]
    public void AGameFolderIsAlwaysInsideCommon(string value)
    {
        Directory.CreateDirectory(Path.Combine(_root, "settings"));
        InstallDir(value);
        Assert.Null(_library.GetInstallDir(42));
        Assert.Empty(_library.EnumerateInstalled());
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html></html>")]
    [InlineData("\r\n {\"error\":\"limit\"}")]
    [InlineData("")]
    public void AnErrorPageIsNotInstalledAsALua(string body)
    {
        string file = Path.Combine(_root, "42.lua");
        File.WriteAllText(file, body);

        Assert.False(Call("InstallManifest", new DownloadedFile(file, "42.lua"), 42L, "TestGame").Ok);
        Assert.Null(_installer.ReadInstalledLua(42));
    }

    [Fact]
    public void AnArchiveWithNothingForSteamIsNotASuccess() =>
        Assert.False(Call("InstallManifest", new DownloadedFile(Zip(("readme.txt", "hi")), "42.zip"), 42L, "TestGame").Ok);

    [Fact]
    public void AmongSeveralLuasOnlyTheOneOfTheGameIsInstalled()
    {
        Assert.True(Call("InstallManifest", new DownloadedFile(Zip(("install.lua", "addappid(42)"), ("readme.lua", "-- hi")),
            "42.zip"), 42L, "TestGame").Ok);
        Assert.Contains("addappid(42)", File.ReadAllText(_installer.ReadInstalledLua(42)!));
    }

    [Theory]
    [InlineData("https://notsteamdb.info/app/730", null)]
    [InlineData("https://store.steampowered.com.evil.example/app/730", null)]
    [InlineData("https://www.steamdb.info/app/730/", 730L)]
    [InlineData("https://store.steampowered.com/app/730/x", 730L)]
    public void OnlyRealSteamSitesNameAGame(string link, long? expected) =>
        Assert.Equal(expected, SteamLinkParser.AppIdFrom(link));

    [Fact]
    public void ListsSentAsNullCountAsEmpty()
    {
        var listing = JsonSerializer.Deserialize<DenuvoListingsResponse>("{\"games\":[{\"appid\":\"1\",\"tags\":null}],\"tags\":null}")!;
        Assert.Empty(listing.Tags);
        Assert.Empty(Assert.Single(listing.Games).Tags);
        Assert.Empty(JsonSerializer.Deserialize<DenuvoFixesResponse>("{\"fixes\":null}")!.Fixes);
    }

    [Fact]
    public void RequestTimesFromAWrongClockAreIgnored()
    {
        File.WriteAllText(Path.Combine(_root, "cache.json"),
            $"{{\"SteamApiRequestTimes\":[999999999999999999,-5,{DateTimeOffset.UtcNow.AddYears(1).ToUnixTimeMilliseconds()}]}}");
        var cache = new CacheService(_root);
        Assert.Equal(3, cache.GetSteamApiRequestTimes().Count());

        _ = new SteamAppInfoCache(cache, NullLogger<SteamAppInfoCache>.Instance, _root, new HttpClient()); // used to throw
    }
}
