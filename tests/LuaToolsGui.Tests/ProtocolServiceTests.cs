using System.IO;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

public class ProtocolServiceTests
{
    [Theory]
    [InlineData("luatools://game/220", "game", 220L, false)]
    [InlineData("luatools://game/220/", "game", 220L, false)]
    [InlineData("LUATOOLS://Install/220", "install", 220L, false)]
    [InlineData("luatools://install/silent/220", "install", 220L, true)]
    [InlineData("luatools://install/silent/220/", "install", 220L, true)]
    [InlineData("luatools://manage/3768760", "manage", 3768760L, false)]
    public void ValidLinksAreUnderstood(string url, string action, long appId, bool silent) =>
        Assert.Equal((action, (long?)appId, silent), ProtocolService.Parse(url));

    [Theory]
    [InlineData("luatools://game/0")]
    [InlineData("luatools://game/-3")]
    [InlineData("luatools://install/+220")]
    [InlineData("luatools://install/4294967296")]
    [InlineData("luatools://install/220/extra")]
    [InlineData("luatools://install/")]
    [InlineData("luatools://delete/220")]
    [InlineData("https://game/220")]
    [InlineData("")]
    public void AnythingElseIsIgnored(string url) =>
        Assert.Equal((null, null, false), ProtocolService.Parse(url));

    [Fact]
    public void EveryPendingLinkIsHandedOutOnceAndInOrder()
    {
        using var dir = new TempDir();
        var now = DateTime.UtcNow;
        ProtocolService.WritePending("luatools://game/1", dir.Path, now);
        ProtocolService.WritePending("luatools://game/2", dir.Path, now);
        ProtocolService.WritePending("luatools://game/3", dir.Path, now.AddMilliseconds(5));

        Assert.Equal(["luatools://game/1", "luatools://game/2", "luatools://game/3"],
            ProtocolService.TakePending(dir.Path, now));
        Assert.Empty(ProtocolService.TakePending(dir.Path, now));
    }

    [Fact]
    public void ALinkFromLongAgoIsDropped()
    {
        using var dir = new TempDir();
        var now = DateTime.UtcNow;
        ProtocolService.WritePending("luatools://install/1", dir.Path, now.AddHours(-3));
        ProtocolService.WritePending("luatools://install/2", dir.Path, now);

        Assert.Equal(["luatools://install/2"], ProtocolService.TakePending(dir.Path, now));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    private const string Mine = @"D:\zip\current\LuaTools.exe";
    private const string Installed = @"C:\Users\me\AppData\Local\BetterLuaTools\current\LuaTools.exe";

    [Fact]
    public void APortableCopyLeavesTheLinksWithTheInstalledOne()
    {
        string owner = ProtocolService.CommandFor(Installed);
        Assert.False(ProtocolService.ShouldRegister(Mine, owner, portable: true, _ => true));
        // ...but takes them when that program is gone, when nobody has them, or when they are already its own.
        Assert.True(ProtocolService.ShouldRegister(Mine, owner, portable: true, _ => false));
        Assert.True(ProtocolService.ShouldRegister(Mine, null, portable: true, _ => true));
        Assert.True(ProtocolService.ShouldRegister(Mine, ProtocolService.CommandFor(Mine), portable: true, _ => true));
    }

    [Fact]
    public void AnInstalledCopyAlwaysTakesTheLinks() =>
        Assert.True(ProtocolService.ShouldRegister(Installed, ProtocolService.CommandFor(Mine), portable: false, _ => true));

    [Theory]
    [InlineData("\"C:\\a b\\x.exe\" \"%1\"", @"C:\a b\x.exe")]
    [InlineData("C:\\x.exe %1", @"C:\x.exe")]
    [InlineData("C:\\x.exe", @"C:\x.exe")]
    [InlineData("\"", null)]
    [InlineData(null, null)]
    public void TheOwnerIsReadFromTheCommand(string? command, string? exe) =>
        Assert.Equal(exe, ProtocolService.ExeOf(command));

    [Theory]
    [InlineData("https://store.steampowered.com/gamepad/app/220/", 220L)]
    [InlineData("https://store.steampowered.com/app/220?l=brazilian", 220L)]
    [InlineData("https://store.steampowered.com/app/220", 220L)]
    [InlineData("https://store.steampowered.com/app/220abc", null)]
    [InlineData("https://steamdb.info/app/220-x/", null)]
    [InlineData("steam://run/440//-novid", 440L)]
    public void AStoreLinkMustNameTheWholeId(string text, long? expected) =>
        Assert.Equal(expected, SteamLinkParser.AppIdFrom(text));
}

/// <summary>A folder of its own for one test, removed afterwards.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("btl-test-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, recursive: true); } catch { } }
}
