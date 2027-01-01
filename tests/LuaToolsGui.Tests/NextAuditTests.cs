using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class NextAuditTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-next-").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private (LuaInstaller Installer, string Luas) Installer()
    {
        string steam = Path.Combine(_root, "steam");
        Directory.CreateDirectory(steam);
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = steam };
        var service = new SteamService(settings);
        Directory.CreateDirectory(service.StPlugInDir!);
        return (new LuaInstaller(service, settings, null!, null!), service.StPlugInDir!);
    }

    [Fact]
    public void ADamagedLuaBesideTheRightOneDoesNotStopTheArchive()
    {
        string path = Path.Combine(_root, "two.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var (name, text) in new[] { ("bad.lua", new string('x', 5000)), ("game.lua", "addappid(42)\n") })
                using (var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open()))
                    w.Write(text);
        byte[] bytes = File.ReadAllBytes(path);
        bytes[30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28)] = 0x07;
        File.WriteAllBytes(path, bytes);
        var (installer, luas) = Installer();

        Assert.False(installer.InstallZip(path, 42).AnyFailed);
        Assert.Equal("addappid(42)\n", File.ReadAllText(Path.Combine(luas, "42.lua")));
    }

    [Fact]
    public void RemovingTakesZeroPaddedAndReadOnlyLuasAndNoOthers()
    {
        var (_, luas) = Installer();
        foreach (string name in new[] { "220.lua", "0220.lua", "220.lua.disabled", "2200.lua", "Steamtools.lua", "220.lua.bak" })
            File.WriteAllText(Path.Combine(luas, name), "");
        File.SetAttributes(Path.Combine(luas, "220.lua"), FileAttributes.ReadOnly);

        Assert.Equal(3, LuaInstaller.DeleteLuas(luas, 220).Count);
        Assert.Equal(["220.lua.bak", "2200.lua", "Steamtools.lua"],
            Directory.GetFiles(luas).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void LockingADepotAgainBringsBackOnlyThePinThatWasInUse()
    {
        const string lua = "--setManifestid(43, \"1\")\nsetManifestid(43, \"2\")\n";
        string back = LuaEditor.SetDepotLocked(LuaEditor.SetDepotLocked(lua, 43, false), 43, true);
        Assert.Equal("setManifestid(43, \"2\")", Assert.Single(back.Split('\n'), l => l.StartsWith("setManifestid")));
    }

    private sealed class Held : HttpMessageHandler
    {
        public readonly TaskCompletionSource Asked = new(), Release = new();
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Body = "";
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Asked.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new HttpResponseMessage(Status) { Content = new StringContent(Body) };
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task ARenewalAnsweredAfterSigningOutDoesNotSignInAgain(HttpStatusCode status)
    {
        string file = Path.Combine(_root, "auth.dat");
        File.WriteAllBytes(file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(new StoredAuth
        {
            RefreshToken = "fake", AccessToken = "fake", ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1),
        }), null, DataProtectionScope.CurrentUser));
        var server = new Held { Status = status, Body = "{\"access_token\":\"renewed\",\"refresh_token\":\"next\",\"expires_in\":3600}" };
        var auth = new AuthService(file, server);
        var start = auth.InitializeAsync();
        await server.Asked.Task;
        auth.SignOut();
        server.Release.SetResult();

        Assert.False(await start);
        Assert.False(auth.IsSignedIn);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task APageThatGivesUpOnRyuuDoesNotMarkItAsFailed()
    {
        var api = new LuaToolsApiClient(null!, null!, null!);
        var server = new Held { Body = "[]" };
        typeof(LuaToolsApiClient).GetField("_ryuuHttp", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(api, new HttpClient(server) { BaseAddress = new Uri("https://example.invalid/") });
        using var brief = new CancellationTokenSource();
        var first = api.GetRyuuFixesAsync(42, brief.Token);
        await server.Asked.Task;
        brief.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        server.Release.SetResult();
        await api.GetRyuuFixesAsync(42);
        Assert.Equal(1, server.Calls); // the same request served both
        Assert.Null(typeof(LuaToolsApiClient).GetField("_ryuuFixesFailedAtMs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(api));
    }

    [Fact]
    public void AnAppListSavedBeforeTheFileCouldBeReadReplacesTheOldOne()
    {
        string dir = Path.Combine(_root, "cache");
        new CacheService(dir).SaveHardwareAppIds([1, 2], 10);
        CacheService cache;
        using (new FileStream(Path.Combine(dir, "cache.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            cache = new CacheService(dir);
            cache.SaveHardwareAppIds([2, 3], 20);
        }
        cache.OnboardingComplete = true;
        Assert.Equal([2L, 3L], new CacheService(dir).GetHardwareAppIds());
    }

    [Fact]
    public void AFixThatNamesAFileTwiceStillGivesTheOriginalBack()
    {
        string steam = Path.Combine(_root, "steam"), game = Path.Combine(steam, "steamapps", "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_42.acf"), "\"installdir\" \"TestGame\"");
        string original = Path.Combine(game, "Game.dll");
        File.WriteAllText(original, "original");
        string archive = Path.Combine(_root, "fix.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            foreach (string name in new[] { "Game.dll", "game.dll" })
                using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("from " + name);
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = steam };
        var library = new SteamLibraryService(new SteamService(settings));
        var index = new AppliedFixIndexService(library, Microsoft.Extensions.Logging.Abstractions.NullLogger<AppliedFixIndexService>.Instance, _root);
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!, new ToastService(), null!, null!, null!, index, null!);

        var result = (JobResult)typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(factory, [new DownloadedFile(archive, "fix.zip"), 42L, "test", "TestGame", CancellationToken.None])!;
        Assert.True(result.Ok, result.Message);
        Assert.Equal("from game.dll", File.ReadAllText(original));

        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.Equal("original", File.ReadAllText(original));
    }

    [Fact]
    public async Task AFixRevertedWhileItsLanguagesAreLookedUpDoesNotComeBack()
    {
        string ini = Path.Combine(_root, "OnlineFix.ini"), record = Path.Combine(_root, ".luatools-fix", "fix.json");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(ini, "[Main]\r\nLanguage=english\r\n");
        ManifestJobFactory.WriteFixRecord(record, new DenuvoFixRecord { AppId = 620, FixId = "fix",
            Files = [new() { RelativePath = "OnlineFix.ini", Action = "added", HashAfter = FileHash.Sha256(ini) }] });

        Assert.False(await FixLanguage.SyncAsync(_root, record, "brazilian", true, _ =>
        {
            File.Delete(ini);
            File.Delete(record);
            return Task.FromResult<IReadOnlyCollection<string>?>(["english", "brazilian"]);
        }));
        Assert.False(File.Exists(ini));
        Assert.False(File.Exists(record));
    }

    [Fact]
    public void WhatAToolReadsAndWritesIsSeen()
    {
        using var self = Process.GetCurrentProcess();
        ulong before = DepotDownloaderService.BytesMoved(self);
        File.WriteAllBytes(Path.Combine(_root, "big"), new byte[1 << 20]);
        Assert.True(DepotDownloaderService.BytesMoved(self) >= before + (1 << 20));
    }

    [Fact]
    public void ClearingSettingsHeldForAMomentStillClearsThem()
    {
        string dir = Path.Combine(_root, "plain");
        var settings = new SettingsService(dir) { SteamPathOverride = @"C:\Somewhere" };
        string file = Assert.Single(Directory.GetFiles(dir, "settings.json"));
        // Held for a moment, as an antivirus does: too long for a delete, not for the write that is tried again.
        var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _ = Task.Delay(60).ContinueWith(_ => held.Dispose());
        settings.SteamPathOverride = null;
        Assert.True(!File.Exists(file) || !File.ReadAllText(file).Contains("Somewhere"));
    }
}
