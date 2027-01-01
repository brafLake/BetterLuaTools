using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class Second5FixTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-second5-").FullName;
    private string Game => Path.Combine(_root, "steamapps", "common", "TestGame");

    private (SettingsService, SteamService, SteamLibraryService, AppliedFixIndexService) Steam()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(_root, "steamapps", "appmanifest_42.acf"), "\"appid\" \"42\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root, RyuuMode = "off" };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        return (settings, steam, library, new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _root));
    }

    private JobResult Apply(ManifestJobFactory factory, string text)
    {
        string zipPath = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("game.dll").Open()))
            writer.Write(text);
        var apply = typeof(ManifestJobFactory).GetMethod("ApplyDenuvoFix", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (JobResult)apply.Invoke(factory,
            [new DownloadedFile(zipPath, "fix.zip"), 42L, "test", "TestGame", CancellationToken.None])!;
    }

    [Fact]
    public void AReadOnlyFileLeavesNoBackupBehindToStandForALaterVersion()
    {
        var (settings, _, library, index) = Steam();
        var factory = new ManifestJobFactory(null!, null!, settings, null!, library, null!,
            new ToastService(), null!, null!, null!, index, null!);
        string dll = Path.Combine(Game, "game.dll");
        File.WriteAllText(dll, "version 1");
        File.SetAttributes(dll, FileAttributes.ReadOnly);

        Assert.False(Apply(factory, "fixed").Ok);

        File.SetAttributes(dll, FileAttributes.Normal);
        File.WriteAllText(dll, "version 2"); // the game is updated
        Assert.True(Apply(factory, "fixed").Ok);
        Assert.True(factory.RevertDenuvoFix(42, "test", "TestGame").Ok);
        Assert.Equal("version 2", File.ReadAllText(dll));
    }

    [Fact]
    public void TheDrmBackupIsTheExeThatWasJustReplaced()
    {
        string exe = Path.Combine(_root, "game.exe"), unpacked = exe + ".unpacked.exe";
        foreach (string version in new[] { "1", "2" }) // a game update brings a protected exe back
        {
            File.WriteAllText(exe, "PROTECTED " + version);
            File.WriteAllText(unpacked, "UNPACKED " + version);
            SteamlessService.SwapIn(exe, unpacked);
        }
        Assert.Equal("UNPACKED 2", File.ReadAllText(exe));
        Assert.Equal("PROTECTED 2", File.ReadAllText(exe + ".bak"));
    }

    private sealed class Site : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<a href=\"Test.Game.Fix.Repair.Steam.rar\">x</a>      15-Dec-2026 23:40     21M"),
            });
    }

    [Fact]
    public async Task AGameOnlyOnlineFixHasCanStillBeOpenedFromSteam()
    {
        var (settings, steam, library, index) = Steam();
        // lua.tools does not answer and Ryuu is off: no list has this game.
        var api = (LuaToolsApiClient)RuntimeHelpers.GetUninitializedObject(typeof(LuaToolsApiClient));
        var page = new FixesViewModel(api, null!, null!, new ToastService(), settings, null!, null!, library, steam, index,
            new OnlineFixSite(new HttpClient(new Site())));

        await page.OpenForAppIdAsync(42);

        Assert.Equal("Test Game", page.SelectedGame?.Name);
        Assert.True(OnlineFixSite.IsOnlineFix(Assert.Single(page.Fixes).Id));
    }

    public void Dispose()
    {
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
