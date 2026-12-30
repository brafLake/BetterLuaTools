using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.Services.Downloads;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class ThirdAuditTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-third-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ADroppedArchiveIsComparedByTheGamesOwnLua()
    {
        string zip = Path.Combine(_root, "42.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            foreach (int id in new[] { 7, 42 })
                using (var w = new StreamWriter(archive.CreateEntry(id + ".lua").Open())) w.Write($"addappid({id})\naddappid({id}1)\n");
        var read = typeof(DropInstallViewModel).GetMethod("ExtractLuaFromZip", BindingFlags.NonPublic | BindingFlags.Static)!;
        var lua = (LuaContents)read.Invoke(null, [zip, 42L])!;
        Assert.Contains(lua.Entries, e => e.Id == 421);
        Assert.DoesNotContain(lua.Entries, e => e.Id == 71);
    }

    private sealed class Waits(Task<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer.WaitAsync(ct);
    }

    [Fact]
    public async Task APageThatGivesUpDoesNotTakeTheDepotsFromTheOthers()
    {
        var answer = new TaskCompletionSource<HttpResponseMessage>();
        var info = new SteamDepotInfo(new Waits(answer.Task));
        using var leaving = new CancellationTokenSource();
        var left = info.GetAsync(42, leaving.Token);
        var stays = info.GetAsync(42);
        leaving.Cancel();
        Assert.Null(await left.WaitAsync(TimeSpan.FromSeconds(10)));
        answer.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("{\"data\":{\"42\":{\"depots\":{\"43\":{}}}}}") });
        Assert.Equal(43, Assert.Single((await stays.WaitAsync(TimeSpan.FromSeconds(10)))!.Depots).Id);
    }

    private AppliedFixIndexService Index() => new(
        new SteamLibraryService(new SteamService(new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root })), NullLogger<AppliedFixIndexService>.Instance, _root);

    [Fact]
    public async Task AnUnpluggedDriveKeepsItsFixesInTheList()
    {
        char free = "QRSTUVWXYZ".First(c => !Directory.Exists(c + ":\\"));
        Index().Add(42, "away", "Game", free + ":\\Games\\Game", "2026", 1);
        Index().Add(43, "gone", "Other", Path.Combine(_root, "deleted"), "2026", 1);
        Assert.Empty(await Index().ListAsync());
        string kept = File.ReadAllText(Path.Combine(_root, "applied-fixes.json"));
        Assert.Contains("away", kept);
        Assert.DoesNotContain("gone", kept);
    }

    [Fact]
    public void AListThatIsOnlyLockedIsNotReplacedByAnEmptyOne()
    {
        Index().Add(42, "first", "Game", "C:\\Game", "2026", 1);
        string file = Path.Combine(_root, "applied-fixes.json");
        // Cannot be read, but can be replaced.
        using (new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Write | FileShare.Delete))
            Index().Add(43, "second", "Other", "C:\\Other", "2026", 1);
        Assert.Contains("first", File.ReadAllText(file));
    }
}
