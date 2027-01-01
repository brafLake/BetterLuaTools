using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>What the pages keep, and say, when they are loaded again or searched.</summary>
public sealed class PageStateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-page-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static void Set(object page, string field, object? value) =>
        page.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, value);

    [Fact]
    public void TheLuaBeingEditedSurvivesAReloadOfTheSameGameOnly()
    {
        var settings = new SettingsService(Path.Combine(_root, "settings.json"));
        var tools = new GameToolsViewModel(new SteamService(settings), null!, null!, null!, null!, null!, null!);
        var vault = new LuaVault(() => _root, Path.Combine(_root, "vault"));
        var page = new BuildsViewModel(new SteamService(settings), vault, null!, null!, null!,
            null!, null!, settings, null!, null!, null!, null!, tools);
        string lua = Path.Combine(_root, "10.lua");
        File.WriteAllText(lua, "addappid(10)");

        void Opened(long appId)
        {
            // Only the start of the handler matters here; the rest needs the whole program.
            var tile = new LuaTileViewModel(appId, Path.Combine(_root, $"{appId}.lua"), default, "Game", false);
            Set(page, "_activeGame", tile);
            Set(page, "_refreshingVariants", true);
            Set(page, "_suppressDepotReload", true);
            try
            {
                typeof(BuildsViewModel).GetMethod("OnActiveGameChanged", BindingFlags.NonPublic | BindingFlags.Instance,
                    [typeof(LuaTileViewModel)])!.Invoke(page, [tile]);
            }
            finally { Set(page, "_refreshingVariants", false); }
        }

        Opened(10);
        page.EditCommand.Execute(null);
        page.EditorText = "addappid(10) -- typed";
        page.DepotSearchText = "abc";
        Opened(10);
        Assert.True(page.IsEditing);
        Assert.Equal("addappid(10) -- typed", page.EditorText);
        Assert.Equal("abc", page.DepotSearchText);

        File.WriteAllText(lua, "addappid(10)\naddappid(11)"); // changed elsewhere: saving would undo it
        Opened(10);
        Assert.False(page.IsEditing);

        page.EditCommand.Execute(null);
        Opened(20);
        Assert.False(page.IsEditing);
        Assert.Equal("", page.DepotSearchText);
    }

    /// <summary>online-fix.me, answering when told to.</summary>
    private sealed class SlowSite(Task open) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await open;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<a href=\"Test.Game.Fix.Repair.Steam.rar\">x</a>      15-Dec-2026 23:40     21M"),
            };
        }
    }

    private FixesViewModel Fixes(ToastService toast, OnlineFixSite? site = null)
    {
        string game = Path.Combine(_root, "steamapps", "common", "TestGame");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(_root, "steamapps", "appmanifest_42.acf"), "\"appid\" \"42\" \"name\" \"Test Game\" \"installdir\" \"TestGame\"");
        var settings = new SettingsService(Path.Combine(_root, "settings")) { SteamPathOverride = _root, RyuuMode = "off" };
        var steam = new SteamService(settings);
        var library = new SteamLibraryService(steam);
        var index = new AppliedFixIndexService(library, NullLogger<AppliedFixIndexService>.Instance, _root);
        var api = (LuaToolsApiClient)RuntimeHelpers.GetUninitializedObject(typeof(LuaToolsApiClient)); // offline
        return new FixesViewModel(api, null!, null!, toast, settings, null!, null!, library, steam, index, site);
    }

    private static FixGameCardVm Card(string appId, string name) => new(new DenuvoGameListing { AppId = appId, Name = name });

    [Fact]
    public async Task ASlowGameThatWasClosedDoesNotKeepOthersFromOpening()
    {
        var open = new TaskCompletionSource();
        var page = Fixes(new ToastService(), new OnlineFixSite(new HttpClient(new SlowSite(open.Task))));
        var first = Card("42", "Test Game");

        var slow = page.OpenGameCommand.ExecuteAsync(first);
        page.CloseDetailCommand.Execute(null);
        Assert.True(page.OpenGameCommand.CanExecute(Card("7", "Other")));
        var again = page.OpenGameCommand.ExecuteAsync(first); // the same game twice lists its fixes once
        open.SetResult();
        await Task.WhenAll(slow, again).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Single(page.Fixes);
        Assert.False(page.IsLoadingFixes);
    }

    [Fact]
    public async Task AFixSearchWithoutResultsSaysSoAndNotAnOldError()
    {
        var page = Fixes(new ToastService());
        Assert.False(await page.LoadAsync(force: true)); // offline, nothing to show
        Assert.Equal(LuaToolsGui.Resources.Strings.Fixes_Err_Load, page.EmptyMessage);

        Set(page, "_allGames", new List<FixGameCardVm> { Card("42", "Test Game") });
        page.SearchText = "zzzz";
        typeof(FixesViewModel).GetMethod("ApplyFilter", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page, null);
        Assert.True(page.IsEmpty);
        Assert.Equal(LuaToolsGui.Resources.Strings.Manage_Empty_NoMatch, page.EmptyMessage);
    }
}
