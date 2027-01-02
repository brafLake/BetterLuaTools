using System.IO;
using System.IO.Compression;
using System.Reflection;
using LuaToolsGui.Services;
using LuaToolsGui.Services.AppInfo;
using LuaToolsGui.Services.GameData;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Bugs that came with the original LuaTools.</summary>
public class InheritedBugTests
{
    private static VdfTable App(params (string Exe, string Extra)[] entries)
    {
        VdfTable app = new(), launch = new();
        for (int i = 0; i < entries.Length; i++)
        {
            var e = new VdfTable();
            e.SetText("executable", entries[i].Exe);
            e.SetText("vacmodulefilename", entries[i].Extra);
            e.EnsureTable("config").SetText("oslist", "windows");
            launch.Items.Add(VdfProperty.Table(i.ToString(), e));
        }
        app.EnsureTable("config").Items.Add(VdfProperty.Table("launch", launch));
        return app;
    }

    [Fact]
    public void ClearingTheOnlySystemOfALaunchOptionIsSaved()
    {
        var app = App(("a.exe", "a.dll"));
        var options = LaunchOption.ReadAll(app);
        options[0].OsList = "";
        LaunchOption.WriteAll(app, options);
        Assert.False(LaunchModStore.Differs(options, LaunchOption.ReadAll(app)));
    }

    [Fact]
    public void ANewLaunchOptionTakesNothingFromTheOneWhosePlaceItGot()
    {
        var app = App(("a.exe", "a.dll"), ("b.exe", "b.dll"));
        var kept = LaunchOption.ReadAll(app)[0];
        LaunchOption[] options = [new() { Executable = "new.exe" }, kept];
        LaunchOption.Renumber(options);
        LaunchOption.WriteAll(app, options);
        var launch = app.GetTable("config")!.GetTable("launch")!;
        Assert.Null(launch.GetTable("0")!.GetText("vacmodulefilename"));
        Assert.Equal("a.dll", launch.GetTable("1")!.GetText("vacmodulefilename"));
    }

    [Fact]
    public void AQuoteInSteamsConfigDoesNotHideTheKeysAfterIt()
    {
        string key = new('a', 64);
        var keys = DonateKeysService.ExtractKeys(
            "\"r\"\n{\n\"name\" \"a \\\" c\"\n\"path\" \"C:\\\\\"\n\"depots\"\n{\n\"43\"\n{\n\"DecryptionKey\" \"" + key + "\"\n}\n}\n}");
        Assert.Equal([("43", key)], keys);
    }

    [Theory]
    [InlineData("{x}")]
    [InlineData("a \\\"b\\\" }")]
    public void ANicknameWithBracesOrQuotesKeepsTheRightAccount(string nick) =>
        Assert.Equal(2u, SteamAccount.FromLoginUsers(
            "\"users\"{\"76561197960265729\"{\"PersonaName\" \"old\" \"timestamp\" \"5\"}" +
            "\"76561197960265730\"{\"PersonaName\" \"" + nick + "\" \"timestamp\" \"9\"}}"));

    [Theory]
    [InlineData("42.lua", "42.lua", "readme.lua", "7.lua")]
    [InlineData("free name.lua", "free name.lua")]
    public void AnArchiveGivesAGameItsOwnLua(string expected, params string[] inside)
    {
        using var data = new MemoryStream();
        using (var zip = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
            foreach (string name in inside) zip.CreateEntry(name);
        using var archive = new ZipArchive(data);
        Assert.Equal(expected, Assert.Single(LuaInstaller.LuasFor(archive, 42)).Name);
    }

    private static readonly FieldInfo DropQueue =
        typeof(DropInstallViewModel).GetField("_queue", BindingFlags.NonPublic | BindingFlags.Instance)!;

    [Fact]
    public async Task FilesDroppedWhileAnAnswerIsPendingJoinTheBatch()
    {
        var drop = new DropInstallViewModel(null!, null!, null!, null!);
        DropQueue.SetValue(drop, new Queue<string>(["1.lua"]));
        await drop.HandleDropAsync(["2.lua"]);
        Assert.Equal(["1.lua", "2.lua"], (Queue<string>)DropQueue.GetValue(drop)!);
    }

    [Fact]
    public async Task ABatchThatFailsDoesNotHoldTheNextOne()
    {
        var drop = new DropInstallViewModel(null!, null!, null!, null!);
        await Assert.ThrowsAnyAsync<Exception>(() => drop.HandleDropAsync(["1.lua"]));
        Assert.Null(DropQueue.GetValue(drop));
    }

    [Fact]
    public void PickingAnotherGameEndsTheChoiceOfDepots()
    {
        string dir = Directory.CreateTempSubdirectory("btl-pick-").FullName;
        try
        {
            var settings = new SettingsService(Path.Combine(dir, "settings.json"));
            var tools = new GameToolsViewModel(new SteamService(settings), null!, null!, null!, null!, null!, null!);
            var page = new BuildsViewModel(new SteamService(settings), new LuaVault(() => dir, Path.Combine(dir, "vault")), null!, null!, null!,
                null!, null!, settings, null!, null!, null!, null!, tools);
            typeof(BuildsViewModel).GetField("_pickingFor", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page, 10L);
            page.IsSelectMode = true;
            page.DepotPicks = [new() { DepotId = 11, Title = "", Meta = "", Size = 1 }];
            typeof(BuildsViewModel).GetMethod("OnActiveGameChanged", BindingFlags.NonPublic | BindingFlags.Instance,
                [typeof(LuaTileViewModel)])!.Invoke(page, [null]);
            Assert.False(page.IsSelectMode);
            Assert.Empty(page.DepotPicks);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
