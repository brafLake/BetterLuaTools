using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class PluginFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"plugfolder_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private string Folder(string name, string file, string text)
    {
        string dir = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(dir, "public"));
        File.WriteAllText(Path.Combine(dir, "public", file), text);
        return dir;
    }

    [Fact]
    public void TheNewFolderReplacesTheOldOneWhole()
    {
        string old = Folder("plugin", "gone.js", "old"), fresh = Folder("fresh", "luatools.js", "new");
        Folder("plugin.old", "x.js", "left by a run that stopped");

        PluginInstallerService.ReplaceFolder(fresh, old);

        Assert.Equal("new", File.ReadAllText(Path.Combine(old, "public", "luatools.js")));
        Assert.False(File.Exists(Path.Combine(old, "public", "gone.js")));
        Assert.Equal(["fresh", "plugin"], Directory.GetDirectories(_root).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void AFolderThatCannotBeCopiedLeavesTheOldOneWorking()
    {
        string old = Folder("plugin", "luatools.js", "old"), fresh = Folder("fresh", "luatools.js", "new");
        using (File.Open(Path.Combine(fresh, "public", "luatools.js"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => PluginInstallerService.ReplaceFolder(fresh, old));

        Assert.Equal("old", File.ReadAllText(Path.Combine(old, "public", "luatools.js")));
    }
}
