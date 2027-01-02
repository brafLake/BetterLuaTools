using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class BootstrapTomlTests
{
    [Theory]
    [InlineData("[update] # updater\nenabled = false # keep disabled\n", true)]
    [InlineData("[update]\n[other] # another section\nenabled = false\n", false)]
    [InlineData("[update]\n[[other]] # array table\nenabled = false\n", false)]
    [InlineData("[other]\nenabled = false\n[update] # updater\nenabled = true\n", false)]
    [InlineData("[update] # updater\n  enabled = false\n[other]\nenabled = true\n", true)]
    [InlineData("[update]\nenabled = true\n", false)]
    public void Update_setting_is_read_from_its_own_table(string content, bool expected)
    {
        string dir = Directory.CreateTempSubdirectory("night-watcher-").FullName;
        try
        {
            string path = Path.Combine(dir, "opensteamtool.toml");
            File.WriteAllText(path, content);
            Assert.Equal(expected, BetterLuaToolsBootstrap.IsTomlUpdateDisabled(path));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
