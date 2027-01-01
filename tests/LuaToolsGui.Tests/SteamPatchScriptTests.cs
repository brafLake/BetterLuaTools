using System.Diagnostics;
using System.IO;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>The install and uninstall scripts against a made-up Steam folder. Get-Process is shadowed, so
/// a Steam running on this PC is neither seen nor closed.</summary>
public sealed class SteamPatchScriptTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-patch-").FullName;
    private static readonly string[] Dlls = ["OpenSteamTool.dll", "dwmapi.dll"];

    private string Steam => Path.Combine(_root, "Steam");
    private string Data => Path.Combine(_root, "data");
    private string Backup => Path.Combine(Data, "betterluatools-backup", "steam-bst-original");

    private static string Packaging()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "packaging", "patch-steam.ps1")))
                return Path.Combine(dir.FullName, "packaging");
        throw new DirectoryNotFoundException("packaging");
    }

    private int Run(string script, string arguments)
    {
        string wrapper = Path.Combine(_root, "run.ps1");
        File.WriteAllText(wrapper, "function Get-Process { }\r\nfunction Start-Process { throw 'no' }\r\n" +
            $"& '{Path.Combine(Packaging(), script)}' {arguments}\r\nexit $LASTEXITCODE\r\n");
        var info = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -File \"{wrapper}\"") { UseShellExecute = false, CreateNoWindow = true };
        // A test run started from PowerShell 7 would hand its module path to 5.1.
        info.Environment.Remove("PSModulePath");
        using var process = Process.Start(info)!;
        Assert.True(process.WaitForExit(60_000));
        return process.ExitCode;
    }

    private string Payload(string build, string version = "1.1.1")
    {
        string dir = Path.Combine(_root, build);
        Directory.CreateDirectory(dir);
        foreach (var name in Dlls) File.WriteAllText(Path.Combine(dir, name), $"ours v{version}-btl build {build}");
        return dir;
    }

    private void MakeSteam()
    {
        Directory.CreateDirectory(Steam);
        File.WriteAllText(Path.Combine(Steam, "steam.exe"), "");
    }

    private int Patch(string build, string version = "1.1.1") => Run("patch-steam.ps1",
        $"-PayloadDir '{Payload(build, version)}' -SteamDir '{Steam}' -DataDir '{Data}'");

    private int Restore() => Run("restore-steam.ps1",
        $"-BackupDir '{Backup}' -LogPath '{Path.Combine(Data, "restore.log")}'");

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a backup folder left that way by an older version
    public void UninstallAfterAnUpdateRemovesOurDlls(bool alreadyAffected)
    {
        MakeSteam();
        Assert.Equal(0, Patch("one"));
        Assert.Equal(0, Patch("two"));
        if (alreadyAffected)
            foreach (var name in Dlls)
                File.WriteAllText(Path.Combine(Backup, name), "ours v1.1.1-btl build one");

        Assert.Equal(0, Restore());

        foreach (var name in Dlls) Assert.False(File.Exists(Path.Combine(Steam, name)), name);
    }

    [Fact]
    public void ADllHeldOpenLeavesThePairAsItWas()
    {
        MakeSteam();
        Assert.Equal(0, Patch("one"));
        using (File.Open(Path.Combine(Steam, "dwmapi.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.NotEqual(0, Patch("two"));

        foreach (var name in Dlls)
            Assert.EndsWith("build one", File.ReadAllText(Path.Combine(Steam, name)));
    }

    [Theory]
    [InlineData("1.1.1", "1.2.0", false)]
    [InlineData("1.1.1", "1.2.0", true)] // an official DLL was there before us
    [InlineData("1.2.0", "1.1.1", false)]
    [InlineData("1.2.0", "1.1.1", true)]
    public void AnotherVersionOfOurDllIsNeverTakenForTheOfficialOne(string first, string next, bool official)
    {
        MakeSteam();
        if (official)
            foreach (var name in Dlls) File.WriteAllText(Path.Combine(Steam, name), "official build");
        Assert.Equal(0, Patch("one", first));
        Assert.Equal(0, Patch("two", next));

        Assert.Equal(0, Restore());

        foreach (var name in Dlls)
        {
            string path = Path.Combine(Steam, name);
            if (official) Assert.Equal("official build", File.ReadAllText(path));
            else Assert.False(File.Exists(path), name);
        }
    }

    [Fact]
    public void AReadOnlyDllIsStillReplaced()
    {
        MakeSteam();
        string dll = Path.Combine(Steam, "dwmapi.dll");
        File.WriteAllText(dll, "official build");
        File.SetAttributes(dll, FileAttributes.ReadOnly);

        Assert.Equal(0, Patch("one"));

        Assert.EndsWith("build one", File.ReadAllText(dll));
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
}
