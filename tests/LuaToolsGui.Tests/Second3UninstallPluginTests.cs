using System.Diagnostics;
using System.IO;
using System.Text.Json;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Uninstalling takes the store plugin's loader out of Steam. Get-Process is shadowed in the script
/// run, so a Steam running on this PC is neither seen nor closed.</summary>
public sealed class Second3UninstallPluginTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-plugin-").FullName;
    private string Steam => Path.Combine(_root, "Steam à parte");
    private string Marker => Path.Combine(Steam, ".cef-enable-remote-debugging");

    private static string Script()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "packaging", "restore-steam.ps1")))
                return Path.Combine(dir.FullName, "packaging", "restore-steam.ps1");
        throw new DirectoryNotFoundException("packaging");
    }

    private static void Run(string file, string arguments)
    {
        var info = new ProcessStartInfo(file, arguments) { UseShellExecute = false, CreateNoWindow = true };
        info.Environment.Remove("PSModulePath");
        using var process = Process.Start(info)!;
        Assert.True(process.WaitForExit(60_000));
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public void UninstallRemovesThePluginLoaderWhenThereIsNoBackup()
    {
        Directory.CreateDirectory(Steam);
        foreach (var name in new[] { "steam.exe", "winmm.dll", "winmm_real.dll", "keep.dll" })
            File.WriteAllText(Path.Combine(Steam, name), name);
        Run("cmd.exe", $"/c mklink /j \"{Marker}\" \"{Path.Combine(_root, "nowhere")}\"");

        string wrapper = Path.Combine(_root, "run.ps1");
        File.WriteAllText(wrapper, "function Get-Process { }\r\nfunction Start-Process { throw 'no' }\r\n" +
            $"& '{Script()}' -BackupDir '{Path.Combine(_root, "none")}' -LogPath '{Path.Combine(_root, "log")}' -PluginDir '{Steam}'\r\n" +
            "exit $LASTEXITCODE\r\n", System.Text.Encoding.UTF8);
        Run("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -File \"{wrapper}\"");

        Assert.False(File.Exists(Path.Combine(Steam, "winmm.dll")));
        Assert.False(File.Exists(Path.Combine(Steam, "winmm_real.dll")));
        Assert.DoesNotContain(Marker, Directory.GetFileSystemEntries(Steam));
        Assert.True(File.Exists(Path.Combine(Steam, "keep.dll")));
    }

    [Fact]
    public void OnlyTheRecordedLoaderCountsAsOurs()
    {
        Directory.CreateDirectory(Steam);
        string loader = Path.Combine(Steam, "winmm.dll"), manifest = Path.Combine(_root, "installed.json");
        File.WriteAllText(loader, "loader");
        Assert.False(PluginInstallerService.HasRecordedLoader(Steam, manifest));

        File.WriteAllText(manifest, JsonSerializer.Serialize(new { DllShas = new Dictionary<string, string> { ["winmm.dll"] = AssetHash.OfFile(loader) } }));
        Assert.True(PluginInstallerService.HasRecordedLoader(Steam, manifest));

        File.WriteAllText(loader, "somebody else's winmm.dll");
        Assert.False(PluginInstallerService.HasRecordedLoader(Steam, manifest));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Marker)) Directory.Delete(Marker); Directory.Delete(_root, recursive: true); }
        catch { /* temp */ }
    }
}
