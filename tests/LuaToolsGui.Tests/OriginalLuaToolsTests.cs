using System.Diagnostics;
using System.IO;
using LuaToolsGui.Models;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Installing over the original LuaTools, which most people already have, and going back to it.</summary>
public class OriginalLuaToolsTests
{
    // ── [lua] paths ──

    [Theory]
    [InlineData("", "[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("[stats]\nenable_api = true", "[stats]\nenable_api = true\n\n[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("[lua]\n# paths = []\n\n[cloud]\nenabled = true\n",
        "[lua]\npaths = [\"config/stplug-in\"]\n# paths = []\n\n[cloud]\nenabled = true\n")]
    [InlineData("[lua]", "[lua]\npaths = [\"config/stplug-in\"]")]
    [InlineData("[lua]\npaths = []\n", "[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("# mine\n[lua]\npaths = [\"D:/luas\"] # [keep]\n", "# mine\n[lua]\npaths = [\"config/stplug-in\", \"D:/luas\"] # [keep]\n")]
    [InlineData("[lua]\npaths = [\n  \"D:/a\", # a]\n  'E:\\b',\n]\nx = 1\n",
        "[lua]\npaths = [\"config/stplug-in\", \n  \"D:/a\", # a]\n  'E:\\b',\n]\nx = 1\n")]
    public void OurFolderIsAddedAndTheRestStays(string before, string after) =>
        Assert.Equal(after, UnlockerService.WithLuaPath(before)?.ReplaceLineEndings("\n"));

    [Fact]
    public void WindowsLineEndingsStay() =>
        Assert.Equal("[lua]\r\npaths = [\"config/stplug-in\"]\r\n[x]\r\n", UnlockerService.WithLuaPath("[lua]\r\n[x]\r\n"));

    [Theory]
    [InlineData("[lua]\npaths = [\"config/stplug-in\"]\n")]
    [InlineData("[lua]\npaths = [\"D:/a\", \"config\\\\stplug-in\\\\\"]\n")]
    [InlineData("[lua]\npaths = ['Config\\stplug-in']\n")]
    // Not something that can be edited without breaking it; the DLL loads our folder anyway.
    [InlineData("[lua]\npaths = [\"D:/a\"\n")]
    [InlineData("[lua]\npaths = \"D:/a\"\n")]
    [InlineData("[lua]\npaths = [\"D:/a\" \"E:/b\"]\n")]
    [InlineData("lua.paths = [\"D:/a\"]\n")]
    [InlineData("lua = { paths = [\"D:/a\"] }\n[x]\n")]
    public void NothingIsWrittenWhenThereIsNothingToAdd(string text) => Assert.Null(UnlockerService.WithLuaPath(text));

    // ── mode ──

    [Theory]
    [InlineData(null, "BetterSteamTools v1.1.1-btl", UnlockerMode.Bst)]
    [InlineData(null, "somebody else's build", null)]
    [InlineData("Custom", "BetterSteamTools v1.1.1-btl", UnlockerMode.Custom)]
    public void OurDllInSteamIsTheModeUntilThePersonChooses(string? stored, string dll, UnlockerMode? expected)
    {
        using var dir = new TempDir();
        string steam = Directory.CreateDirectory(dir.File("Steam")).FullName;
        File.WriteAllText(Path.Combine(steam, "steam.exe"), "");
        File.WriteAllText(Path.Combine(steam, "OpenSteamTool.dll"), dll);
        var settings = new SettingsService(dir.File("settings.json")) { SteamPathOverride = steam, SelectedMode = stored };

        var unlocker = new UnlockerService(new SteamService(settings), settings, null!, null!);

        Assert.Equal(expected, unlocker.SelectedMode);
        Assert.Equal(stored, settings.SelectedMode); // the original reads this file too
    }

    // ── links and shared files ──

    [Fact]
    public void ALinkGivenToTheOriginalReachesUsOnce()
    {
        using var dir = new TempDir();
        string file = dir.File("protocol_url.tmp");
        File.WriteAllText(file, "luatools://install/220\r\n");
        Assert.Equal(["luatools://install/220"], ProtocolService.TakeFromOriginal(file, DateTime.UtcNow));
        Assert.Empty(ProtocolService.TakeFromOriginal(file, DateTime.UtcNow));

        File.WriteAllText(file, "luatools://install/220");
        Assert.Empty(ProtocolService.TakeFromOriginal(file, DateTime.UtcNow.AddHours(2)));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void WhatANewerOriginalKeepsInTheCacheSurvivesOurSaves()
    {
        using var dir = new TempDir();
        File.WriteAllText(dir.File("cache.json"), """{"LoadedAppIds":[220],"FromTheFuture":{"a":[1,2]}}""");
        new CacheService(dir.Path).OnboardingComplete = true;
        string saved = File.ReadAllText(dir.File("cache.json"));
        Assert.Contains("FromTheFuture", saved);
        Assert.Contains("220", saved);
        Assert.DoesNotContain("Extra", saved);
    }

    [Fact]
    public void PermissionIsAskedOnlyWhenSteamsFolderNeedsIt()
    {
        using var dir = new TempDir();
        string dll = dir.File("dwmapi.dll");
        File.WriteAllText(dll, "x");
        Assert.True(BetterLuaToolsBootstrap.CanWrite(dir.Path));
        using (new FileStream(dll, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.True(BetterLuaToolsBootstrap.CanWrite(dir.Path)); // loaded by a Steam that is open
        Assert.Equal([dll], Directory.GetFileSystemEntries(dir.Path)); // nothing left behind

        File.SetAttributes(dll, FileAttributes.ReadOnly);
        Assert.False(BetterLuaToolsBootstrap.CanWrite(dir.Path));
        File.SetAttributes(dll, FileAttributes.Normal);
        Assert.False(BetterLuaToolsBootstrap.CanWrite(dir.File("missing")));
        Assert.False(BetterLuaToolsBootstrap.CanWrite(Environment.GetFolderPath(Environment.SpecialFolder.System))
            && !Environment.IsPrivilegedProcess); // a folder of Windows itself
    }

    [Fact]
    public void TheShortcutsOfTheOriginalOpenOursAndGoBack()
    {
        using var dir = new TempDir();
        string original = dir.File("original.exe"), ours = dir.File("ours.exe"), other = dir.File("other.exe");
        foreach (string exe in new[] { original, ours, other }) File.WriteAllText(exe, "x");
        string old = dir.File("LuaTools.lnk"), mine = dir.File("BetterLuaTools.lnk"), foreign = dir.File("LuaTools notes.lnk");
        OriginalShortcuts.Write(old, original); OriginalShortcuts.Write(mine, ours); OriginalShortcuts.Write(foreign, other);

        Assert.Equal(1, OriginalShortcuts.Retarget([dir.Path, dir.File("missing")], [original], ours));
        Assert.Equal(ours, OriginalShortcuts.TargetOf(old), ignoreCase: true);
        Assert.Equal(other, OriginalShortcuts.TargetOf(foreign), ignoreCase: true);
        Assert.Equal(0, OriginalShortcuts.Retarget([dir.Path], [original], ours));

        Assert.Equal(1, OriginalShortcuts.Retarget([dir.Path], [ours], original, n => !n.Contains("Better")));
        Assert.Equal(original, OriginalShortcuts.TargetOf(old), ignoreCase: true);
        Assert.Equal(ours, OriginalShortcuts.TargetOf(mine), ignoreCase: true);
    }

    [Theory]
    [InlineData(false, false)] // uninstalled before: the plugin went with it, so the welcome offers it again
    [InlineData(true, true)]   // the Setup run over a working install changes nothing
    public void InstalledAgainTheWelcomeOffersTheMissingPlugin(bool pluginInSteam, bool stillSeen)
    {
        using var dir = new TempDir();
        new CacheService(dir.Path).OnboardingComplete = true;
        BetterLuaToolsBootstrap.AfterInstall(new CacheService(dir.Path), pluginInSteam);
        Assert.Equal(stillSeen, new CacheService(dir.Path).OnboardingComplete);
    }

    // ── the Steam folder: the real helper scripts, on a made-up Steam ──

    [Fact]
    public void ALibraryIsUntouchedByInstallUpdateAndUninstall()
    {
        using var t = new FakeSteam();
        t.Put("OpenSteamTool.dll", "official 1"); t.Put("dwmapi.dll", "official proxy"); t.Put("xinput1_4.dll", "OpenSteamTool loader");
        t.Put("opensteamtool.toml", "# mine\r\n[lua]\r\npaths = [\"D:/luas\"] # keep\r\n\r\n[update]\r\nenabled = true # yes\r\n");
        t.Put(@"config\stplug-in\220.lua", "addappid(220)\nsetManifestid(221,\"5\")\n");
        t.Put(@"config\stplug-in\400.lua.disabled", "addappid(400)");
        t.Put(@"config\depotcache\221_5.manifest", "old place");
        t.Put(@"depotcache\221_6.manifest", "m");
        t.Put(@"steamapps\common\Game\.luatools-fix\k.json", "{}");
        var before = t.Snapshot();

        Assert.Equal(0, t.Patch());
        Assert.Contains("v1.1.1-btl", t.Read("OpenSteamTool.dll"));
        Assert.Equal("# mine\r\n[lua]\r\npaths = [\"D:/luas\"] # keep\r\n\r\n[update]\r\nenabled = false # yes\r\n", t.Read("opensteamtool.toml"));
        t.Payload("v1.1.1-btl second build");
        Assert.Equal(0, t.Patch());
        Assert.Contains("second", t.Read("OpenSteamTool.dll"));
        Assert.Equal(before.Where(f => !Ours(f.Key)), t.Snapshot().Where(f => !Ours(f.Key)));

        Assert.Equal(0, t.Restore());
        Assert.Equal(before, t.Snapshot());

        static bool Ours(string name) => name is "OpenSteamTool.dll" or "dwmapi.dll" or "opensteamtool.toml";
    }

    [Fact]
    public void WhatThePersonChangedMeanwhileStaysAfterUninstalling()
    {
        using var t = new FakeSteam();
        t.Put("opensteamtool.toml", "[lua]\npaths = [\"config/stplug-in\"]\n");
        Assert.Equal(0, t.Patch());
        t.Put("opensteamtool.toml", "[lua]\npaths = [\"config/stplug-in\", \"D:/new\"]\n\n[update]\nenabled = false\n\n[cloud]\nenabled = true\n");
        Assert.Equal(0, t.Restore());
        Assert.Equal("[lua]\npaths = [\"config/stplug-in\", \"D:/new\"]\n\n[cloud]\nenabled = true\n", t.Read("opensteamtool.toml"));
        Assert.False(t.Has("OpenSteamTool.dll"));
    }

    [Fact]
    public void OurOwnConfigurationFileGoesUnlessItWasUsed()
    {
        using (var t = new FakeSteam())
        {
            Assert.Equal(0, t.Patch());
            Assert.Contains("config/stplug-in", t.Read("opensteamtool.toml"));
            Assert.Equal(0, t.Restore());
            Assert.Equal(["steam.exe"], t.Snapshot().Keys);
        }
        using (var t = new FakeSteam())
        {
            Assert.Equal(0, t.Patch());
            t.Put("opensteamtool.toml", t.Read("opensteamtool.toml") + "\n[cloud]\nenabled = true\n");
            Assert.Equal(0, t.Restore());
            Assert.Contains("[cloud]", t.Read("opensteamtool.toml"));
            Assert.DoesNotContain("[update]", t.Read("opensteamtool.toml"));
        }
    }

    [Fact]
    public void ComingFromSteamToolsItsLoaderIsSetAsideAndComesBack()
    {
        using var t = new FakeSteam();
        t.Put("dwmapi.dll", "steamtools a"); t.Put("xinput1_4.dll", "steamtools b");
        t.Put(@"config\stplug-in\220.lua", "addappid(220)");
        var before = t.Snapshot();
        Assert.True(BetterLuaToolsBootstrap.HasOtherUnlocker(t.Steam));
        Assert.Equal(0, t.Patch());
        Assert.False(t.Has("xinput1_4.dll"));
        Assert.False(BetterLuaToolsBootstrap.HasOtherUnlocker(t.Steam));
        Assert.Equal("addappid(220)", t.Read(@"config\stplug-in\220.lua"));
        Assert.Equal(0, t.Restore());
        Assert.Equal(before, t.Snapshot());
    }

    [Fact]
    public void ANewerOfficialBuildIsTheOneThatComesBack()
    {
        using var t = new FakeSteam();
        t.Put("OpenSteamTool.dll", "official 1"); t.Put("dwmapi.dll", "proxy 1");
        Assert.Equal(0, t.Patch());
        t.Put("OpenSteamTool.dll", "official 2"); t.Put("dwmapi.dll", "proxy 2"); // from the original's Mode page
        Assert.Equal(0, t.Patch());
        Assert.Contains("v1.1.1-btl", t.Read("OpenSteamTool.dll"));
        Assert.Equal(0, t.Restore());
        Assert.Equal("official 2", t.Read("OpenSteamTool.dll"));
        Assert.Equal("proxy 2", t.Read("dwmapi.dll"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // an earlier version of ours, with its own loader, was installed over the original
    public void TheOriginalLoaderIsTheSameFileAsOurs(bool afterAnOlderVersion)
    {
        using var t = new FakeSteam();
        t.Put("OpenSteamTool.dll", "official 1"); t.Put("dwmapi.dll", "official proxy");
        var before = t.Snapshot();
        if (afterAnOlderVersion)
        {
            Assert.Equal(0, t.Patch());
            File.Delete(Path.Combine(t.Steam, "dwmapi.dll")); // taken away by an antivirus
        }
        t.Payload("v1.1.1-btl second build", "official proxy");
        Assert.Equal(0, t.Patch());
        Assert.Contains("second", t.Read("OpenSteamTool.dll"));
        Assert.Equal("official proxy", t.Read("dwmapi.dll"));
        Assert.Equal(0, t.Restore());
        Assert.Equal(before, t.Snapshot());
    }

    [Fact]
    public void AnOfficialBuildPutOverOursIsLeftAlone()
    {
        using var t = new FakeSteam();
        t.Put("OpenSteamTool.dll", "official 1"); t.Put("dwmapi.dll", "proxy 1");
        Assert.Equal(0, t.Patch());
        t.Put("OpenSteamTool.dll", "official 2"); t.Put("dwmapi.dll", "proxy 2");
        Assert.Equal(0, t.Restore());
        Assert.Equal("official 2", t.Read("OpenSteamTool.dll"));
        Assert.Equal("proxy 2", t.Read("dwmapi.dll"));
    }

    /// <summary>Runs packaging\*.ps1 against temporary folders. Copies of the scripts are used in which no
    /// process is looked up, started or stopped, so the real Steam cannot be reached.</summary>
    private sealed class FakeSteam : IDisposable
    {
        private readonly TempDir _dir = new();
        public string Steam => _dir.File("Steam (x86)");
        private string Data => _dir.File("data dir");
        private string Pay => _dir.File("pay load");

        public FakeSteam()
        {
            Put("steam.exe", "x");
            Payload("v1.1.1-btl first build");
            foreach (string name in new[] { "patch-steam.ps1", "restore-steam.ps1" })
            {
                string script = File.ReadAllText(Path.Combine(Root(), "packaging", name));
                int at = script.IndexOf("$ErrorActionPreference = 'Stop'", StringComparison.Ordinal);
                Assert.True(at > 0);
                File.WriteAllText(_dir.File(name), script.Insert(at,
                    "function Get-Process { }\r\nfunction Start-Process { throw 'not in a test' }\r\n"));
            }
        }

        public void Payload(string dll, string proxy = "our proxy")
        {
            Directory.CreateDirectory(Pay);
            File.WriteAllText(Path.Combine(Pay, "OpenSteamTool.dll"), dll);
            File.WriteAllText(Path.Combine(Pay, "dwmapi.dll"), proxy);
        }

        public void Put(string name, string text)
        {
            string path = Path.Combine(Steam, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }

        public bool Has(string name) => File.Exists(Path.Combine(Steam, name));
        public string Read(string name) => File.ReadAllText(Path.Combine(Steam, name));

        public SortedDictionary<string, string> Snapshot() => new(Directory
            .EnumerateFiles(Steam, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Steam, f), File.ReadAllText), StringComparer.Ordinal);

        public int Patch() => Run("patch-steam.ps1", "-PayloadDir", Pay, "-SteamDir", Steam, "-DataDir", Data);
        public int Restore() => Run("restore-steam.ps1",
            "-BackupDir", Path.Combine(Data, "betterluatools-backup", "steam-bst-original"), "-LogPath", Path.Combine(Data, "log.txt"));

        private int Run(string script, params string[] args)
        {
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", _dir.File(script) }.Concat(args))
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            Assert.True(p.WaitForExit(60_000));
            return p.ExitCode;
        }

        private static string Root()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !Directory.Exists(Path.Combine(dir, "packaging"))) dir = Path.GetDirectoryName(dir);
            return dir!;
        }

        public void Dispose() => _dir.Dispose();
    }
}
