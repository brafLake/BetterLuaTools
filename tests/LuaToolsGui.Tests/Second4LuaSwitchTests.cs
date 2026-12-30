using System.Text;
using LuaToolsGui.Services;
using Xunit;

namespace LuaToolsGui.Tests;

/// <summary>Switching a depot or DLC back on must not turn a remark, or an older line, into code.</summary>
public sealed class Second4LuaSwitchTests
{
    [Fact]
    public void ARemarkThatNamesTheDepotStaysARemark()
    {
        const string lua = "--addappid(5, 1, \"aa\") -- Depot\r\n-- addappid(5) was removed\r\n";
        Assert.Equal("addappid(5, 1, \"aa\") -- Depot\r\n-- addappid(5) was removed\r\n",
            LuaEditor.SetDepotEnabled(lua, 5, true));
        Assert.Equal("-- setManifestid(5,\"1\") is gone",
            LuaEditor.SetDepotLocked("-- setManifestid(5,\"1\") is gone", 5, true));
    }

    [Fact]
    public void SwitchingADlcBackOnLeavesTheRemarkAlone()
    {
        byte[] old = Encoding.UTF8.GetBytes("-- addappid(5) was removed\n-- addappid(5)\n");
        Assert.Equal("-- addappid(5) was removed\naddappid(5)\n",
            Encoding.UTF8.GetString(DlcLuaMerge.SwitchOn(old, new HashSet<long> { 5 })));
    }

    [Theory]
    [InlineData("setManifestid(5,\"222\")\n-- setManifestid(5,\"111\")\n")]
    [InlineData("-- setManifestid(5,\"111\")\nsetManifestid(5,\"222\")\n")]
    public void UnlockingAndLockingAgainKeepsTheSameVersion(string lua)
    {
        string again = LuaEditor.SetDepotLocked(LuaEditor.SetDepotLocked(lua, 5, false), 5, true);
        Assert.Equal(lua, again);
    }

    [Fact]
    public void APinCommentedByAutoUpdateStillLocks() =>
        Assert.Equal("setManifestid(5,\"1\")", LuaEditor.SetDepotLocked("-- setManifestid(5,\"1\")", 5, true));
}
