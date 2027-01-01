using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public sealed class DrmSwapTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("btl-drm-").FullName;

    [Fact]
    public void AnUnpackedExeThatCannotBeMovedLeavesTheGameExeInPlace()
    {
        string exe = Path.Combine(_root, "game.exe"), unpacked = exe + ".unpacked.exe";
        File.WriteAllText(exe, "ORIGINAL");
        File.WriteAllText(unpacked, "UNPACKED");
        // What an antivirus scanning the new file does.
        using (File.Open(unpacked, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => SteamlessService.SwapIn(exe, unpacked));

        Assert.Equal("ORIGINAL", File.ReadAllText(exe));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
