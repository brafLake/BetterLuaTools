using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class RemovalAndFixStateTests : IDisposable
{
    private const long AppId = 220;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);
    private readonly TempDir _dir = new();
    private readonly Dispatcher _ui;

    public RemovalAndFixStateTests()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => { ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run(); })
            { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ui = ready.Task.WaitAsync(Limit).GetAwaiter().GetResult();
    }

    private sealed class Services(params object[] all) : IServiceProvider
    {
        public object? GetService(Type t) => all.FirstOrDefault(t.IsInstanceOfType);
    }

    [Fact]
    public async Task AGameRemovedWhileItsLuaIsBeingWrittenStaysRemoved()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        var steam = new SteamService(settings);
        var cache = new CacheService(_dir.Path);
        Directory.CreateDirectory(steam.StPlugInDir!);
        string live = Path.Combine(steam.StPlugInDir!, $"{AppId}.lua");
        File.WriteAllText(live, "addappid(220)\n");
        var installer = new LuaInstaller(steam, settings, cache,
            new LuaVault(() => steam.StPlugInDir, Path.Combine(_dir.Path, "vault")));
        var queue = _ui.Invoke(() => new DownloadQueue(cache, NullLogger<DownloadQueue>.Instance));
        await _ui.Invoke(() => queue.StartAsync(default));
        var installing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string staged = Path.Combine(_dir.Path, "staged.lua");
        File.WriteAllText(staged, "addappid(220)\n");
        queue.Enqueue(new DownloadJob(DownloadKind.Manifest, $"manifest:{AppId}", AppId, "game", "add", null,
            (_, _, _) => Task.FromResult(new DownloadedFile(staged, "220.lua")),
            async (file, _, _) =>
            {
                installing.SetResult();
                await goOn.Task;
                return new JobResult(!installer.InstallLuaFile(file.FilePath, AppId).AnyFailed, "ok");
            }));
        await installing.Task.WaitAsync(Limit);

        installer.Remove(AppId);
        var again = App.RemoveAgainAsync(installer, queue, AppId, queue.CancelLuaWriters(AppId));
        goOn.SetResult();
        await again.WaitAsync(Limit);

        Assert.False(File.Exists(live));
        await _ui.Invoke(() => queue.StopAsync(default));
    }

    [Fact]
    public async Task RemovingAGameStopsTheFixThatWouldWriteItsLuaAgain()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        var steam = new SteamService(settings);
        var cache = new CacheService(_dir.Path);
        var plugin = steam.StPlugInDir!;
        Directory.CreateDirectory(plugin);
        var live = Path.Combine(plugin, $"{AppId}.lua");
        File.WriteAllText(live, "addappid(220)\n");
        var installer = new LuaInstaller(steam, settings, cache,
            new LuaVault(() => plugin, Path.Combine(_dir.Path, "vault")));
        var queue = _ui.Invoke(() => new DownloadQueue(cache, NullLogger<DownloadQueue>.Instance));
        await _ui.Invoke(() => queue.StartAsync(default));
        var add = _ui.Invoke(() => new PluginAddService(null!, null!, null!, null!, queue, null!, null!, installer)
            { WriteLog = _ => { } });
        var server = new HttpServerService(installer, steam, cache, new Services(add, queue),
            NullLogger<HttpServerService>.Instance);

        // The job HandleApplyFix queues for the "manifest" slot of a fix, still downloading.
        var download = new TaskCompletionSource<DownloadedFile>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = queue.Enqueue(new DownloadJob(DownloadKind.DenuvoManifest, $"denuvo:{AppId}:f1:manifest", AppId,
            "game", "fix", null,
            (_, _, ct) => download.Task.WaitAsync(ct),
            (file, _, _) =>
            {
                var r = installer.InstallLuaFile(file.FilePath, AppId, forceLocked: true);
                return Task.FromResult(new JobResult(!r.AnyFailed, r.Error ?? "ok"));
            }));
        var jobs = (ConcurrentDictionary<string, BpmFixTracker>)typeof(HttpServerService)
            .GetField("_bpmFixJobs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(server)!;
        jobs[$"{AppId}:f1"] = new BpmFixTracker { AppId = AppId, FixId = "f1", ManifestItem = item };

        // POST /remove/220 (the Remove button stays on the game page while the fix runs).
        await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod("HandleRemove", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(server, [AppId])!;
        Assert.False(File.Exists(live));

        var staged = Path.Combine(_dir.Path, "pinned.lua");
        File.WriteAllText(staged, "addappid(220)\nsetManifestid(221,\"1\")\n");
        download.TrySetResult(new DownloadedFile(staged, "220.lua"));
        await item.Completion.WaitAsync(Limit);

        Assert.False(File.Exists(live), "the removed game came back");
    }

    [Fact]
    public void RemovingAGameForgetsThatItsLuaOnlyFixWasApplied()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings")) { SteamPathOverride = _dir.Path };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        var cache = new CacheService(_dir.Path);
        Directory.CreateDirectory(steam.StPlugInDir!);
        var installer = new LuaInstaller(steam, settings, cache,
            new LuaVault(() => steam.StPlugInDir, Path.Combine(_dir.Path, "vault")));
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _dir.Path);
        var factory = new ManifestJobFactory(null!, null!, settings, installer, library, null!,
            new ToastService(), null!, null!, null!, index, null!);

        var staged = Path.Combine(_dir.Path, "pin.lua");
        File.WriteAllText(staged, "addappid(220)\nsetManifestid(221,\"1\")\n");
        var result = (JobResult)typeof(ManifestJobFactory)
            .GetMethod("InstallDenuvoManifest", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(factory, [new DownloadedFile(staged, "220.lua"), AppId, "game", "f1"])!;
        Assert.True(result.Ok, result.Message);
        var marker = Path.Combine(_dir.Path, "fixstate", "220", "f1.json"); // what IsFixApplied looks for
        Assert.True(File.Exists(marker));

        var fix = new Models.DenuvoFix { Id = "f1", HasManifest = true };
        Assert.True(ManifestJobFactory.IsFixApplied(AppId, null, fix, _dir.Path));

        Assert.NotEmpty(installer.Remove(AppId));
        Assert.False(ManifestJobFactory.IsFixApplied(AppId, null, fix, _dir.Path), "still applied after removal");

        File.WriteAllText(Path.Combine(steam.StPlugInDir!, $"{AppId}.lua"), "addappid(220)\n"); // a plain add
        Assert.False(ManifestJobFactory.IsFixApplied(AppId, null, fix, _dir.Path), "still applied after re-adding");
    }

    [Fact]
    public async Task AnAppliedRyuuFixCanStillBeRevertedAfterRyuuIsTurnedOff()
    {
        var settings = new SettingsService(Path.Combine(_dir.Path, "settings"))
            { SteamPathOverride = _dir.Path, RyuuMode = "off" };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        var apps = Path.Combine(_dir.Path, "steamapps");
        var game = Path.Combine(apps, "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(apps, "appmanifest_220.acf"), "\"installdir\" \"TestGame\"");
        // Applied earlier, while Ryuu was on: its revert record is in the game folder.
        var record = ManifestJobFactory.GetFixRecordPath(game, "ryuu:fix.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, """{"appId":220,"fixId":"ryuu:fix.zip","files":[{"action":"added","relativePath":"a.dll"}]}""");

        var cache = new CacheService(_dir.Path);
        var api = (LuaToolsApiClient)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(LuaToolsApiClient));
        var server = new HttpServerService(null!, steam, cache, new Services(api, library, settings),
            NullLogger<HttpServerService>.Instance);
        typeof(HttpServerService).GetField("_fixLookup", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(server, new DenuvoFixLookup((_, _) => Task.FromResult<Models.DenuvoFixesResponse?>(null)));

        var (_, body) = await (Task<(int, string)>)typeof(HttpServerService)
            .GetMethod("HandleGetFixes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(server, [AppId])!;

        Assert.Contains("ryuu:fix.zip", body); // the page can only revert what this list holds
    }

    public void Dispose()
    {
        _ui.InvokeShutdown();
        _dir.Dispose();
    }
}
