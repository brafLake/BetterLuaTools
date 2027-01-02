using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class SecondNLogTests
{
    [Fact]
    public void A_full_log_starts_over_and_keeps_the_previous_one()
    {
        using var dir = new TempDir();
        string log = dir.File("plugin-backend.log");
        File.WriteAllBytes(log, new byte[PluginLog.MaxBytes]);

        PluginLog.Append(log, "next");

        Assert.True(new FileInfo(log).Length < 100);
        Assert.Equal(PluginLog.MaxBytes, new FileInfo(log + ".old").Length);
    }

    [Theory]
    [InlineData("/fixes/730/status", true)]
    [InlineData("/download-status/730", true)]
    [InlineData("/add-status/730", true)]
    [InlineData("/fixes/730/apply", false)]
    [InlineData("/fixes/730", false)]
    public void Status_polls_are_not_logged(string path, bool poll) =>
        Assert.Equal(poll, HttpServerService.IsPoll(path));
}
