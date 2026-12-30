using System.IO;
using System.Text;
using LuaToolsGui.Services;
using LuaToolsGui.ViewModels;
using Xunit;

namespace LuaToolsGui.Tests;

public class Rev5LuaTests : IDisposable
{
    private const long AppId = 386940;

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), $"rev5_{Guid.NewGuid():N}");
    private readonly string _plugIn;
    private readonly LuaVault _vault;
    private readonly SettingsService _settings;
    private readonly LuaInstaller _installer;

    public Rev5LuaTests()
    {
        _plugIn = Path.Combine(_tmp, "config", "stplug-in");
        Directory.CreateDirectory(_plugIn);
        _vault = new LuaVault(() => _plugIn, Path.Combine(_tmp, "luavault"));
        _settings = new SettingsService(Path.Combine(_tmp, "settings")) { SteamPathOverride = _tmp };
        _installer = new LuaInstaller(new SteamService(_settings), _settings, new CacheService(_tmp), _vault);
        File.WriteAllText(Path.Combine(_tmp, "steam.exe"), "");
    }

    public void Dispose()
    {
        try
        {
            foreach (string f in Directory.EnumerateFiles(_tmp, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_tmp, recursive: true);
        }
        catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ABuildLuaLeftInTheFolderDoesNotKeepARemovedGameInSteam()
    {
        File.WriteAllText(Live, "addappid(386940)");
        string loose = Path.Combine(_plugIn, $"{AppId}_123.lua");
        File.WriteAllText(loose, "addappid(386940)\nsetManifestid(386941, \"1\")");
        string other = Path.Combine(_plugIn, "10_5.lua");
        File.WriteAllText(other, "addappid(10)");

        Assert.Equal(2, _installer.Remove(AppId).Count);

        Assert.False(File.Exists(Live) || File.Exists(loose));
        Assert.True(File.Exists(other));
        Assert.Contains(_vault.GetVariants(AppId), v => v.BuildId == "123"); // still there to be chosen
    }

    [Fact]
    public void AddingAGameTakesTheOldBuildLuaOutOfTheWay()
    {
        string loose = Path.Combine(_plugIn, $"{AppId}_123.lua");
        File.WriteAllText(loose, "addappid(386940)\nsetManifestid(386941, \"1\")");

        Assert.True(_installer.InstallLua(Staged($"{AppId}.lua", "addappid(386940)"), AppId).LuaInstalled);

        Assert.True(File.Exists(Live));
        Assert.False(File.Exists(loose));
        Assert.Contains(_vault.GetVariants(AppId), v => v.BuildId == "123");
    }

    [Fact]
    public void ChoosingAnotherBuildKeepsAnUnsavedEditOfTheLiveOne()
    {
        var a = _vault.Capture(AppId, Staged("a.lua", "addappid(386940) -- a"), LuaVariantKind.Build, "1")!;
        var b = _vault.Capture(AppId, Staged("b.lua", "addappid(386940) -- b"), LuaVariantKind.Build, "2")!;
        Assert.True(_vault.Apply(AppId, a));
        _vault.SetEditBase(AppId, a.Hash);
        Assert.True(_vault.WriteLive(AppId, "addappid(386940) -- edited"));

        Assert.True(_vault.Apply(AppId, b));

        Assert.Contains("-- b", File.ReadAllText(Live));
        Assert.Equal(3, _vault.GetVariants(AppId).Count);
        var kept = Assert.Single(_vault.GetVariants(AppId), v => v.Kind == LuaVariantKind.Preset);
        Assert.True(_vault.Apply(AppId, kept));
        Assert.Contains("-- edited", File.ReadAllText(Live));
        Assert.Equal(3, _vault.GetVariants(AppId).Count); // nothing unsaved this time
    }

    private string Live => Path.Combine(_plugIn, $"{AppId}.lua");

    private string Staged(string name, string text)
    {
        string path = Path.Combine(_tmp, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ReinstallingEndsAPendingEdit_SoSaveCannotOverwriteTheOldBuild()
    {
        _installer.InstallLua(Staged($"{AppId}_100.lua", "addappid(386940)\naddappid(1,0,\"aa\")\n"), AppId);
        var build = _vault.GetVariants(AppId).Single();
        _vault.SetEditBase(AppId, build.Hash);
        _vault.WriteLive(AppId, "addappid(386940)\n--addappid(1,0,\"aa\")\n");

        _installer.InstallLua(Staged($"{AppId}.lua", "addappid(386940)\naddappid(2,0,\"bb\")\n"), AppId);

        Assert.Null(_vault.GetEditBase(AppId));
        Assert.Equal(LuaVariantKind.Default, _vault.GetActiveVariant(AppId)!.Kind);
    }

    [Fact]
    public void TogglingAnotherPresetKeepsThePendingEdit()
    {
        File.WriteAllText(Live, "addappid(1)\n");
        var preset = _vault.SaveText(AppId, "addappid(1)\naddappid(2)\n", "other")!;
        var build = _vault.Capture(AppId, Staged("b.lua", "addappid(1)\naddappid(3)\n"), LuaVariantKind.Build, "100")!;
        _vault.Apply(AppId, build);
        _vault.SetEditBase(AppId, build.Hash);
        _vault.WriteLive(AppId, "addappid(1)\n--addappid(3)\n");

        _vault.UpdateVariant(AppId, preset.Hash, "addappid(1)\n--addappid(2)\n");

        Assert.Equal(build.Hash, _vault.GetEditBase(AppId));
    }

    [Fact]
    public void SaveAsPresetOfTheUntouchedDefaultSurvivesTheNextChange()
    {
        File.WriteAllText(Live, "addappid(386940)\n");
        _vault.SyncDefaultFromLive(AppId);

        var saved = _vault.SaveText(AppId, _vault.ReadLiveText(AppId), null)!;
        _vault.WriteLive(AppId, "addappid(386940)\naddappid(7)\n");
        _vault.SyncDefaultFromLive(AppId);

        Assert.Equal(LuaVariantKind.Preset, saved.Kind);
        Assert.Contains(_vault.GetVariants(AppId), v => v.Hash == saved.Hash);
    }

    // "-- Não" and "-- Versão" as a Windows-1252 editor saves them.
    private static readonly byte[] Ansi =
        Encoding.Latin1.GetBytes("-- Não mexer\r\naddappid(386940)\r\nsetManifestid(1,\"5\") -- Versão\r\n--addappid(9)\r\n");

    private static int Count(byte[] bytes, byte value) => bytes.Count(b => b == value);

    [Fact]
    public void AutoUpdateInstallKeepsAnsiBytes()
    {
        _settings.AutoUpdateApps = true;
        string source = Path.Combine(_tmp, $"{AppId}.lua");
        File.WriteAllBytes(source, Ansi);

        _installer.InstallLua(source, AppId);

        byte[] installed = File.ReadAllBytes(Live);
        Assert.Equal(2, Count(installed, 0xE3));
        Assert.Contains("-- setManifestid", Encoding.Latin1.GetString(installed));
    }

    [Fact]
    public void EditingAnAnsiLuaKeepsItsBytes()
    {
        File.WriteAllBytes(Live, Ansi);

        _vault.WriteLive(AppId, LuaEditor.SetDepotLocked(_vault.ReadLiveText(AppId), 1, locked: false));

        byte[] written = File.ReadAllBytes(Live);
        Assert.Equal(Ansi.Length + 2, written.Length);
        Assert.Equal(2, Count(written, 0xE3));

        var preset = _vault.SaveText(AppId, _vault.ReadLiveText(AppId), "mine")!;
        Assert.Equal(_vault.GetActiveHash(AppId), preset.Hash);
    }

    [Fact]
    public void SwitchingADlcOnKeepsAnsiBytes()
    {
        byte[] result = DlcLuaMerge.SwitchOn(Ansi, new HashSet<long> { 9 });

        Assert.Equal(Ansi.Length - 2, result.Length);
        Assert.Equal(2, Count(result, 0xE3));
    }

    [Fact]
    public void ASemicolonAfterTheCallDoesNotHideTheLine()
    {
        var lua = LuaFileParser.Parse(Staged("s.lua", "addappid(10);\naddappid(11, 1, \"aa\"); -- Depot\n"), 10)!;

        Assert.Equal([10L, 11L], lua.Entries.Select(e => e.Id));
    }

    [Fact]
    public void ALineSwitchedOffWithThreeDashesCanBeSwitchedOn()
    {
        Assert.Equal("addappid(5)", LuaEditor.SetDepotEnabled("---addappid(5)", 5, enabled: true));
    }

    [Fact]
    public void AReadOnlySourceDoesNotLeaveAGameThatCannotBeRemoved()
    {
        _settings.AutoUpdateApps = false;
        string source = Staged($"{AppId}.lua", "addappid(386940)\n");
        File.SetAttributes(source, FileAttributes.ReadOnly);

        _installer.InstallLua(source, AppId);

        Assert.Single(_installer.Remove(AppId));
    }
}

public class Rev5FilterTests
{
    // Removing the picked entry makes the ComboBox hand back null, which no game matches: an empty library.
    [Fact]
    public void TheChosenFilterStaysInItsDropdownWhenNoGameHasItAnyMore()
    {
        var options = new System.Collections.ObjectModel.ObservableCollection<string> { "Any", "Racing", "RPG" };

        ManageViewModel.RebuildOptionList(options, ["RPG"], selected: "Racing");

        Assert.Contains("Racing", options);
    }
}
