using System.Diagnostics;
using System.IO;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Uninstalling after the Steam folder was moved. Get-Process and Get-ItemProperty are shadowed, so
/// neither the Steam nor the registry of this PC is seen.</summary>
public sealed class Rev1MovedSteamTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-moved-").FullName;

    private static string Script()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "packaging", "restore-steam.ps1");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("restore-steam.ps1");
    }

    /// <summary>A backup made for a folder that is gone, and the Steam Windows now has registered.</summary>
    private (string Dll, string Backup, int Exit) Restore(string dllInSteam)
    {
        string steam = Path.Combine(_root, "Moved Steam");
        string backup = Path.Combine(_root, "backup");
        Directory.CreateDirectory(steam);
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(steam, "steam.exe"), "");
        string dll = Path.Combine(steam, "OpenSteamTool.dll");
        File.WriteAllText(dll, dllInSteam);
        File.WriteAllText(Path.Combine(backup, "OpenSteamTool.dll.absent"), "");
        File.WriteAllText(Path.Combine(backup, "steam-dir.txt"), Path.Combine(_root, "Old Steam"));

        string wrapper = Path.Combine(_root, "run.ps1");
        File.WriteAllText(wrapper, "function Get-Process { }\r\nfunction Start-Process { throw 'no' }\r\n" +
            $"function Get-ItemProperty {{ [pscustomobject]@{{ SteamPath = '{steam}'; InstallPath = '{steam}' }} }}\r\n" +
            $"& '{Script()}' -BackupDir '{backup}' -LogPath '{Path.Combine(_root, "restore.log")}'\r\nexit $LASTEXITCODE\r\n");
        var info = new ProcessStartInfo("powershell.exe",
            $"-NoProfile -ExecutionPolicy Bypass -File \"{wrapper}\"") { UseShellExecute = false, CreateNoWindow = true };
        info.Environment.Remove("PSModulePath");
        using var process = Process.Start(info)!;
        Assert.True(process.WaitForExit(60_000));
        return (dll, backup, process.ExitCode);
    }

    [Fact]
    public void OurDllLeavesAMovedSteam()
    {
        var (dll, backup, exit) = Restore("ours v1.1.1-btl");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(dll));
        Assert.False(Directory.Exists(backup));
    }

    [Fact]
    public void AnotherSteamWithoutOurDllIsLeftAlone()
    {
        var (dll, backup, exit) = Restore("official build");

        Assert.Equal(4, exit);
        Assert.Equal("official build", File.ReadAllText(dll));
        Assert.True(Directory.Exists(backup));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
