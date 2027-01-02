using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class AutostartEntryTests
{
    private const string Ours = @"C:\Users\a b\AppData\Local\BetterLuaTools\current\LuaTools.exe";
    private const string Fixed = "\"" + Ours + "\" --minimized";

    [Theory]
    [InlineData(@"""C:\Users\a b\AppData\Local\LuaTools\current\LuaTools.exe"" --minimized", Fixed)]
    [InlineData(@"D:\Portable\LuaTools.exe --minimized", Fixed)]
    [InlineData(Fixed, null)]
    [InlineData(@"""C:\Other\thing.exe""", null)]
    [InlineData("", null)]
    public void TheEntryStartsThisCopy(string now, string? expected) =>
        Assert.Equal(expected, AutostartEntry.Redirected(now, Ours));

    [Fact]
    public async Task APluginFileThatCannotBeReadKeepsWhatWasLoaded()
    {
        string path = Path.GetTempFileName();
        try
        {
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Equal("before", await CefInjectorService.ReadPluginFileAsync(path, "before", default));
        }
        finally { File.Delete(path); }
    }
}
